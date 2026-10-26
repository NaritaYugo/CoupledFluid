using System;
using FluidSimulation;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

// GPUからの読み戻しはチェック内だけで行い、実行時のソルバはGPU上で完結させる。
public static class LinearSolverChecks
{
    public static void Run()
    {
        Check(new Vector3Int(3, 1, 1), LinearSolverMethod.Pcg, 12, false);
        Check(new Vector3Int(171, 3, 1), LinearSolverMethod.Pcg, 30, false);
        Check(new Vector3Int(129, 17, 30), LinearSolverMethod.Pcg, 30, false);
        // 4096を超える部分和があり、多段集約と最後の1グループ集約の両方を通る。
        Check(new Vector3Int(129, 129, 65), LinearSolverMethod.Pcg, 2, false, true);
        Check(new Vector3Int(171, 3, 1), LinearSolverMethod.Jacobi, 40, false);
        Check(new Vector3Int(171, 3, 1), LinearSolverMethod.Pcg, 8, true);
        CheckPressureAssembly();
        Debug.Log("REIMU 3D texture PCG/Jacobi and pressure assembly checks passed.");
    }

    private static RenderTexture Volume(Vector3Int size, GraphicsFormat format)
    {
        var desc = new RenderTextureDescriptor(size.x, size.y)
        {
            dimension = TextureDimension.Tex3D, volumeDepth = size.z,
            graphicsFormat = format, enableRandomWrite = true, depthBufferBits = 0
        };
        var result = new RenderTexture(desc);
        if (!result.Create()) throw new Exception("Test volume allocation failed.");
        return result;
    }

    private static void Upload(RenderTexture target, float[] values)
    {
        var source = new Texture3D(target.width, target.height, target.volumeDepth, TextureFormat.RFloat, false);
        try { source.SetPixelData(values, 0); source.Apply(); Graphics.CopyTexture(source, target); }
        finally { UnityEngine.Object.DestroyImmediate(source); }
    }

    private static void Upload(RenderTexture target, Vector4[] values)
    {
        var source = new Texture3D(target.width, target.height, target.volumeDepth, TextureFormat.RGBAFloat, false);
        try { source.SetPixelData(values, 0); source.Apply(); Graphics.CopyTexture(source, target); }
        finally { UnityEngine.Object.DestroyImmediate(source); }
    }

    private static T[] ReadVolume<T>(RenderTexture source) where T : struct
    {
        var request = AsyncGPUReadback.Request(source);
        request.WaitForCompletion();
        if (request.hasError) throw new Exception("GPU volume readback failed.");
        var values = new T[source.width * source.height * source.volumeDepth];
        int offset = 0;
        // 3Dテクスチャは層ごとに返されるため、先頭層だけでなく全体を読み取る。
        for (int layer = 0; layer < request.layerCount; layer++)
        {
            var data = request.GetData<T>(layer);
            for (int i = 0; i < data.Length; i++) values[offset++] = data[i];
        }
        if (offset != values.Length) throw new Exception("GPU volume readback size mismatch.");
        return values;
    }

    private static void Release(RenderTexture target)
    {
        target.Release(); UnityEngine.Object.DestroyImmediate(target);
    }

    private static void CheckPressureAssembly()
    {
        var shaders = LoadShaders();
        var shader = UnityEngine.Object.Instantiate(shaders.Apic);
        var bed = new Texture2D(2, 2, TextureFormat.RFloat, false);
        var size = new Vector3Int(2, 2, 2);
        var mass = Volume(size, GraphicsFormat.R32_SInt);
        var types = Volume(size, GraphicsFormat.R32_UInt);
        var rhs = Volume(size, GraphicsFormat.R32_SFloat);
        try
        {
            using var matrix = new GpuStencilMatrix(size, shaders.StencilMatrix);
            // 整数テクスチャはSample非対応でもLoadStoreで使えるため、GPUから初期化する。
            var fill = UnityEngine.Object.Instantiate(UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Assets/Scripts/Editor/Checks/CheckData.compute"));
            try
            {
                int kernel = fill.FindKernel("FillIntVolume");
                fill.SetInts("_Size", size.x, size.y, size.z);
                fill.SetInt("_Value", 10000);
                fill.SetTexture(kernel, "_Target", mass);
                fill.Dispatch(kernel, 1, 1, 1);
            }
            finally { UnityEngine.Object.DestroyImmediate(fill); }
            bed.SetPixelData(new[] { -100f, -100f, -100f, -100f }, 0); bed.Apply();
            shader.SetInts("_ApicGridRes", 2, 2, 2); shader.SetInts("_SweGridRes", 2, 2);
            shader.SetFloat("_dxApic", 1); shader.SetFloat("_dxSwe", 1);
            shader.SetVector("_WorldOffset", Vector4.zero);
            int classify = shader.FindKernel("ClassifyPressureCells");
            int build = shader.FindKernel("BuildPressureMatrix");
            shader.SetTexture(classify, "_ApicCellMassRead", mass);
            shader.SetTexture(classify, "_PressureCellType", types);
            shader.SetTexture(classify, "TerrainHeightMap", bed);
            shader.Dispatch(classify, 1, 1, 1);
            shader.SetFloat("_PressureDiagonalShift", 0.01f);
            shader.SetTexture(build, "_PressureCellTypeRead", types);
            shader.SetTexture(build, "_PressureCoefficients", matrix.Coefficients);
            shader.SetTexture(build, "_ApicDivergence", rhs);
            shader.Dispatch(build, 1, 1, 1);
            var rows = ReadVolume<Vector4>(matrix.Coefficients);
            for (int i = 0; i < rows.Length; i++)
            {
                // 上端の外側は圧力0の空気。上段だけ対角係数が1増える。
                var expected = new Vector4(i < 4 ? 3.01f : 4.01f, (i % 2) == 0 ? -1 : 0,
                    ((i / 2) % 2) == 0 ? -1 : 0, i < 4 ? -1 : 0);
                if ((rows[i] - expected).sqrMagnitude > 1e-8f)
                    throw new Exception($"Pressure assembly mismatch {i}: {rows[i]} vs {expected}");
            }
        }
        finally
        {
            Release(mass); Release(types); Release(rhs);
            UnityEngine.Object.DestroyImmediate(shader); UnityEngine.Object.DestroyImmediate(bed);
        }
    }

    private static void Check(Vector3Int size, LinearSolverMethod method, int iterations, bool zero, bool diagonalOnly = false)
    {
        int n = size.x * size.y * size.z;
        var shaders = LoadShaders();
        using var matrix = new GpuStencilMatrix(size, shaders.StencilMatrix);
        using var solver = new GpuLinearSolver(size, shaders.Pcg, shaders.DotProduct);
        var x = Volume(size, GraphicsFormat.R32_SFloat);
        var b = Volume(size, GraphicsFormat.R32_SFloat);
        try
        {
            var rows = new Vector4[n];
            var expected = new float[n];
            var rhs = new float[n];
            var guess = new float[n];
            for (int i = 0; i < n; i++)
            {
                rows[i] = new Vector4(4, !diagonalOnly && i % size.x + 1 < size.x ? -1 : 0, 0, 0);
                expected[i] = zero ? 0 : (float)Math.Sin(i * 0.17) * 2 - 0.5f;
                guess[i] = zero ? 0 : 0.25f;
            }
            for (int i = 0; i < n; i++)
                rhs[i] = 4 * expected[i]
                    - (!diagonalOnly && i % size.x > 0 ? expected[i - 1] : 0)
                    - (!diagonalOnly && i % size.x + 1 < size.x ? expected[i + 1] : 0);
            Upload(matrix.Coefficients, rows); Upload(x, guess); Upload(b, rhs);
            solver.Solve(matrix, x, b, iterations, method, 1e-6f, 1e-8f);
            var actual = ReadVolume<float>(x); var residual = ReadVolume<float>(solver.Residual);
            double rr = 0, bb = 0;
            for (int i = 0; i < n; i++)
            {
                if (!float.IsFinite(actual[i]) || Math.Abs(actual[i] - expected[i]) > 2e-4)
                    throw new Exception($"{method} solution mismatch at {i}/{n}: {actual[i]} vs {expected[i]}");
                double direct = rhs[i] - (4.0 * actual[i]
                    - (!diagonalOnly && i % size.x > 0 ? actual[i - 1] : 0)
                    - (!diagonalOnly && i % size.x + 1 < size.x ? actual[i + 1] : 0));
                if (Math.Abs(direct - residual[i]) > 3e-6) throw new Exception("Residual is not b-Ax.");
                rr += direct * direct; bb += (double)rhs[i] * rhs[i];
            }
            if (Math.Sqrt(rr / Math.Max(bb, 1)) > 3e-6) throw new Exception("Relative residual too large.");
            Upload(x, expected);
            solver.Solve(matrix, x, b, iterations, method, 1e-5f, 1e-5f);
            actual = ReadVolume<float>(x);
            for (int i = 0; i < n; i++)
                if (!float.IsFinite(actual[i]) || Math.Abs(actual[i] - expected[i]) > 2e-4)
                    throw new Exception("Exact initial solution was corrupted.");
        }
        finally { Release(x); Release(b); }
    }

    private static OceanComputeShaders LoadShaders()
    {
        var shaders = UnityEditor.AssetDatabase.LoadAssetAtPath<OceanComputeShaders>("Assets/Settings/OceanComputeShaders.asset");
        if (shaders == null) throw new InvalidOperationException("ComputeShaderの参照アセットが見つかりません。");
        shaders.Validate();
        return shaders;
    }
}
