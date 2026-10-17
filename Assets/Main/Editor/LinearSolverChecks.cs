using System;
using FluidSimulation;
using UnityEngine;

// GPU numerical checks. GetData is intentionally confined to tests, never used in Solve.
public static class LinearSolverChecks
{
    public static void Run()
    {
        Check(3, LinearSolverMethod.Pcg, 12, false);
        Check(513, LinearSolverMethod.Pcg, 30, false); // non-multiple of thread-group size
        Check(65793, LinearSolverMethod.Pcg, 30, false); // multiple reduction levels
        Check(513, LinearSolverMethod.Jacobi, 40, false);
        Check(513, LinearSolverMethod.Pcg, 8, true); // zero RHS and exact zero initial solution
        CheckPressureAssembly();
        Debug.Log("REIMU linear solver numerical checks passed: PCG/Jacobi, nonzero initial guess, true residual, multi-level reduction, zero RHS.");
    }
    private static void CheckPressureAssembly()
    {
        var shader=UnityEngine.Object.Instantiate(UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Main/Solvers/APIC/APICSolver.compute"));
        var bed=new Texture2D(2,2,TextureFormat.RFloat,false);
        try
        {
            using var mass=new ComputeBuffer(8,4);
            using var types=new ComputeBuffer(8,4);
            using var rhs=new ComputeBuffer(8,4);
            using var matrix=new GpuStencilMatrix(new Vector3Int(2,2,2));
            mass.SetData(new[]{10000,10000,10000,10000,10000,10000,10000,10000});
            bed.SetPixelData(new[]{-100f,-100f,-100f,-100f},0);bed.Apply();
            shader.SetInts("_ApicGridRes",2,2,2);shader.SetInts("_SweGridRes",2,2);
            shader.SetFloat("_dxApic",1);shader.SetFloat("_dxSwe",1);shader.SetVector("_WorldOffset",Vector4.zero);
            int classify=shader.FindKernel("ClassifyPressureCells"),build=shader.FindKernel("BuildPressureMatrix");
            shader.SetBuffer(classify,"_ApicMassInt",mass);shader.SetBuffer(classify,"_PressureCellType",types);
            shader.SetTexture(classify,"TerrainHeightMap",bed);shader.Dispatch(classify,1,1,1);
            shader.SetFloat("_PressureDiagonalShift",0.01f);
            shader.SetBuffer(build,"_PressureCellType",types);shader.SetBuffer(build,"_PressureCoefficients",matrix.Coefficients);
            shader.SetBuffer(build,"_ApicDivergence",rhs);shader.Dispatch(build,1,1,1);
            var rows=new Vector4[8];matrix.Coefficients.GetData(rows);
            for(int i=0;i<8;i++)
            {
                var expected=new Vector4(3.01f,(i%2)==0?-1:0,((i/2)%2)==0?-1:0,i<4?-1:0);
                if((rows[i]-expected).sqrMagnitude>1e-8f)throw new Exception($"Pressure assembly mismatch {i}: {rows[i]} vs {expected}");
            }
        }
        finally { UnityEngine.Object.Destroy(shader);UnityEngine.Object.Destroy(bed); }
    }
    private static void Check(int n, LinearSolverMethod method, int iterations, bool zero)
    {
        using var matrix = new GpuStencilMatrix(new Vector3Int(n,1,1));
        using var solver = new GpuLinearSolver(n);
        using var x = new ComputeBuffer(n,4);
        using var b = new ComputeBuffer(n,4);
        var rows = new Vector4[n];
        var expected = new float[n];
        var rhs = new float[n];
        var guess = new float[n];
        for(int i=0;i<n;i++)
        {
            rows[i]=new Vector4(4, i+1<n ? -1 : 0,0,0);
            expected[i]=zero?0:(float)Math.Sin(i*0.17)*2-0.5f;
            guess[i]=zero?0:0.25f;
        }
        for(int i=0;i<n;i++) rhs[i]=4*expected[i]-(i>0?expected[i-1]:0)-(i+1<n?expected[i+1]:0);
        matrix.Coefficients.SetData(rows); x.SetData(guess); b.SetData(rhs);
        solver.Solve(matrix,x,b,iterations,method,1e-6f,1e-8f);
        var actual=new float[n]; var residual=new float[n]; x.GetData(actual); solver.Residual.GetData(residual);
        double rr=0,bb=0;
        for(int i=0;i<n;i++)
        {
            if(!float.IsFinite(actual[i]) || Math.Abs(actual[i]-expected[i])>2e-4)
                throw new Exception($"{method} solution mismatch at {i}/{n}: {actual[i]} vs {expected[i]}");
            double direct=rhs[i]-(4.0*actual[i]-(i>0?actual[i-1]:0)-(i+1<n?actual[i+1]:0));
            if(Math.Abs(direct-residual[i])>3e-6)throw new Exception("Residual is not b-Ax.");
            rr+=direct*direct;bb+=(double)rhs[i]*rhs[i];
        }
        if(Math.Sqrt(rr/Math.Max(bb,1))>3e-6)throw new Exception("Relative residual too large.");
        // Reuse workspace and check a nonzero exact initial solution without division-by-zero corruption.
        x.SetData(expected);
        solver.Solve(matrix,x,b,iterations,method,1e-5f,1e-5f);
        x.GetData(actual);
        for(int i=0;i<n;i++) if(!float.IsFinite(actual[i]) || Math.Abs(actual[i]-expected[i])>2e-4)
            throw new Exception("Exact initial solution was corrupted.");
    }
}
