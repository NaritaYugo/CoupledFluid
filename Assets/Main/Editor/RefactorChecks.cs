using System;
using System.Reflection;
using System.Runtime.InteropServices;
using FluidSimulation;
using UnityEditor;
using UnityEngine;

// シリアライズと所有関係を確認する小規模な回帰チェック。性能測定には使わない。
public static class RefactorChecks
{
    [MenuItem("REIMU/Check C# Settings Migration")]
    public static void CheckSettings()
    {
        var obj = new GameObject("Settings migration check");
        obj.SetActive(false);
        try
        {
            var manager = obj.AddComponent<SimulationManager>();
            JsonUtility.FromJsonOverwrite("{\"settingsVersion\":0,\"m_MaxParticles\":1234,\"m_PcgIterations\":7,\"m_IsoLevelTH\":0.37,\"m_RecordDiagnostics\":true}", manager);
            Invoke(manager, "EnsureSettings");
            var settings = Get<OceanSimulationSettings>(manager, "settings");
            Require(settings.Domain.ParticleCapacity == 1234 && settings.Pressure.Iterations == 7 &&
                Mathf.Approximately(settings.Surface.IsoLevel, 0.37f) && settings.Diagnostics.Record,
                "Legacy simulation settings did not migrate.");
            settings.Pressure.Iterations = 9;
            Invoke(manager, "EnsureSettings");
            Require(Get<OceanSimulationSettings>(manager, "settings").Pressure.Iterations == 9,
                "Migration overwrote new settings.");
            var copy = settings.Copy();
            copy.Domain.ParticleCapacity = 88;
            Require(settings.Domain.ParticleCapacity == 1234, "Settings snapshot shares mutable data.");
            copy.Domain.SweCellsPerMeter = 0;
            bool rejected = false;
            try { copy.Validate(); } catch (ArgumentException) { rejected = true; }
            Require(rejected, "Invalid grid settings were accepted.");

            // SWEだけを上げてもAPIC描画用バッファの制限に当たらないことを確認する。
            var resolution = new OceanSimulationSettings();
            resolution.Domain.SweCellsPerMeter = 4;
            resolution.Validate();
            resolution.Domain.ApicCellsPerMeter = 2;
            resolution.Surface.CellsPerApicCell = 1;
            resolution.Validate();
            resolution.Surface.CellsPerApicCell = 2;
            string sizeError = null;
            try { resolution.Validate(); } catch (ArgumentException error) { sizeError = error.Message; }
            Require(sizeError != null && sizeError.Contains("三角形バッファ"),
                "Oversized APIC surface did not identify the resource causing the failure.");

            var fft = obj.AddComponent<FFTManager>();
            JsonUtility.FromJsonOverwrite("{\"settingsVersion\":0,\"resolution\":512,\"windSpeed\":17,\"domainSizes\":[12,48,192]}", fft);
            Invoke(fft, "EnsureSettings");
            var fftSettings = Get<FftOceanSettings>(fft, "settings");
            Require(fftSettings.resolution == 512 && fftSettings.windSpeed == 17 && fftSettings.domainSizes[2] == 192,
                "Legacy FFT settings did not migrate.");
            var fftCopy = fftSettings.Copy();
            fftCopy.domainSizes[0] = 999;
            Require(fftSettings.domainSizes[0] == 12, "FFT snapshot shares its array.");
            Debug.Log("REIMU settings migration and snapshot checks passed.");
        }
        finally { UnityEngine.Object.DestroyImmediate(obj); }
    }

    // 隔離したEditorプロジェクトで -executeMethod RefactorChecks.RunBatch を指定して実行する。
    public static void RunBatch()
    {
        try { CheckSettings(); }
        catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(1); return; }
        SessionState.SetBool("REIMU.RefactorSmoke", true);
        EditorApplication.EnterPlaymode();
    }

    [InitializeOnLoadMethod]
    private static void Register() => EditorApplication.update += RunWhenPlaying;

    private static void RunWhenPlaying()
    {
        if (!SessionState.GetBool("REIMU.RefactorSmoke", false) || !EditorApplication.isPlaying) return;
        SessionState.SetBool("REIMU.RefactorSmoke", false);
        int errors = 0;
        Application.LogCallback onLog = (message, stack, type) =>
        { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) errors++; };
        Application.logMessageReceived += onLog;
        try
        {
            LinearSolverChecks.Run();
            var settings = new OceanSimulationSettings();
            settings.Domain.Length = new Vector3Int(8, 8, 16);
            settings.Domain.SweCellsPerMeter = 1;
            settings.Domain.ApicCellsPerMeter = 1;
            settings.Domain.ParticleCapacity = 64;
            settings.Surface.CellsPerApicCell = 1;
            settings.Pressure.Iterations = 2;
            var swe = Load("SWESolver"); var apic = Load("APICSolver"); var vox = Load("Voxelizer");
            CheckSurfaceDispatchArgs(vox);
            CheckComponentLifecycle(settings, swe, apic, vox);
            using (var fft = new FftOceanSimulation(new FftOceanSettings { resolution = 8 }, Load("FFTSolver")))
            {
                // 二つのセッションはシェーダーアセットを共有するが、実行状態とバッファは別々に持つ。
                using (var first = new OceanSimulation(settings, swe, apic, vox, fft, 0, Vector3.zero, null, null, null, null))
                using (var second = new OceanSimulation(settings, swe, apic, vox, fft, 0, Vector3.right * 50, null, null, null, null))
                {
                    first.Tick(0, 0, Vector3.zero, default);
                    first.Tick(0.01f, 0.01f, Vector3.zero, default);
                    uint[] idleVoxelArgs = new uint[3];
                    var stateObject = Get<object>(first, "state");
                    var buffersObject = Get<object>(stateObject, "buffers");
                    Get<ComputeBuffer>(buffersObject, "voxelDispatchArgs").GetData(idleVoxelArgs);
                    Require(idleVoxelArgs[0] == 0 && idleVoxelArgs[1] == 0 && idleVoxelArgs[2] == 0,
                        "An empty APIC region still dispatched full-grid voxel work.");
                    second.Tick(0.01f, 0.01f, Vector3.right * 50, default);
                    first.Tick(0.01f, 0.01f, Vector3.right, default);
                    Require(first.WorldOffset != second.WorldOffset, "Sessions share their tracking state.");
                    second.Dispose(); second.Dispose();
                    first.Tick(0.01f, 0.01f, Vector3.right, default);
                }
                // 診断用の読み戻しを含むリソースを解放した後、再生成できることを確認する。
                settings.Diagnostics.Record = true;
                settings.Diagnostics.Warmup = 0;
                settings.Pressure.Method = LinearSolverMethod.Jacobi;
                using (var recreated = new OceanSimulation(settings, swe, apic, vox, fft, 0, Vector3.zero, null, null, null, null))
                    recreated.Tick(0.01f, 1.1f, Vector3.zero, default);
            }
            Require(errors == 0, "GPU smoke check logged errors.");
            Debug.Log("REIMU runtime checks passed: rectangular domain, two sessions, scrolling, repeated disposal, recreation, diagnostic readback.");
            EditorApplication.Exit(0);
        }
        catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        finally { Application.logMessageReceived -= onLog; }
    }

    private static void CheckSurfaceDispatchArgs(ComputeShader asset)
    {
        var shader = UnityEngine.Object.Instantiate(asset);
        using var count = new ComputeBuffer(1, sizeof(uint), ComputeBufferType.Raw);
        using var voxel = new ComputeBuffer(3, sizeof(uint), ComputeBufferType.IndirectArguments);
        using var sweColumn = new ComputeBuffer(3, sizeof(uint), ComputeBufferType.IndirectArguments);
        using var marching = new ComputeBuffer(3, sizeof(uint), ComputeBufferType.IndirectArguments);
        using var splash = new ComputeBuffer(4, sizeof(uint), ComputeBufferType.IndirectArguments);
        using var bounds = new ComputeBuffer(12, sizeof(int));
        using var activeList = new ComputeBuffer(5, sizeof(uint));
        using var particleBuffer = new ComputeBuffer(5, Marshal.SizeOf(typeof(APICParticle)));
        try
        {
            int setup = shader.FindKernel("SetupSurfaceDispatchArgs");
            int accumulate = shader.FindKernel("AccumulateSurfaceBounds");
            int finalize = shader.FindKernel("FinalizeSurfaceDispatchArgs");
            shader.SetInts("_GridSize", 16, 8, 24);
            shader.SetFloat("_CellSize", 1);
            shader.SetVector("_WorldOffset", Vector4.zero);
            shader.SetBuffer(setup, "_ActiveParticleCount", count);
            shader.SetBuffer(setup, "_SurfaceBounds", bounds);
            shader.SetBuffer(setup, "_SplashDrawArgs", splash);
            shader.SetBuffer(accumulate, "_ActiveParticleCount", count);
            shader.SetBuffer(accumulate, "_ActiveParticleList_R", activeList);
            shader.SetBuffer(accumulate, "_ParticleBuffer", particleBuffer);
            shader.SetBuffer(accumulate, "_SurfaceBounds", bounds);
            shader.SetBuffer(finalize, "_SurfaceBounds", bounds);
            shader.SetBuffer(finalize, "_VoxelDispatchArgs", voxel);
            shader.SetBuffer(finalize, "_SweColumnDispatchArgs", sweColumn);
            shader.SetBuffer(finalize, "_MarchingDispatchArgs", marching);
            activeList.SetData(new uint[] { 0, 1, 2, 3, 4 });
            var sample = new APICParticle { position = new Vector3(3.5f, 2.5f, -4.5f), mass = 1 };
            particleBuffer.SetData(new[] { sample, sample, sample, sample, sample });

            foreach (uint particles in new uint[] { 0, 5, 0 })
            {
                count.SetData(new uint[] { particles });
                shader.Dispatch(setup, 1, 1, 1);
                if (particles > 0) shader.Dispatch(accumulate, 1, 1, 1);
                shader.Dispatch(finalize, 1, 1, 1);
                uint[] voxelArgs = new uint[3];
                uint[] sweColumnArgs = new uint[3];
                uint[] marchingArgs = new uint[3];
                uint[] splashArgs = new uint[4];
                int[] surfaceBounds = new int[12];
                voxel.GetData(voxelArgs);
                sweColumn.GetData(sweColumnArgs);
                marching.GetData(marchingArgs);
                splash.GetData(splashArgs);
                bounds.GetData(surfaceBounds);
                Require(voxelArgs[0] == (particles == 0 ? 0u : 2u) &&
                    voxelArgs[1] == (particles == 0 ? 0u : 1u) &&
                    voxelArgs[2] == (particles == 0 ? 0u : 3u), "Voxel dispatch did not follow particle activity.");
                Require(sweColumnArgs[0] == (particles == 0 ? 0u : 2u) &&
                    sweColumnArgs[1] == (particles == 0 ? 0u : 1u) &&
                    sweColumnArgs[2] == (particles == 0 ? 0u : 1u), "SWE column dispatch did not follow particle activity.");
                Require(marchingArgs[0] == (particles == 0 ? 0u : 2u) &&
                    marchingArgs[1] == (particles == 0 ? 0u : 2u) &&
                    marchingArgs[2] == (particles == 0 ? 0u : 2u), "Marching dispatch did not follow particle activity.");
                Require(surfaceBounds[6] == 0 && surfaceBounds[7] == 0 &&
                    surfaceBounds[8] == (particles == 0 ? 0 : 4) &&
                    surfaceBounds[9] == (particles == 0 ? 0 : 8) &&
                    surfaceBounds[10] == (particles == 0 ? 0 : 7) &&
                    surfaceBounds[11] == (particles == 0 ? 0 : 12), "Surface bounds did not follow the particles.");
                Require(splashArgs[0] == particles * 6 && splashArgs[1] == 1 &&
                    splashArgs[2] == 0 && splashArgs[3] == 0, "Splash draw count did not follow particle activity.");
            }
        }
        finally { UnityEngine.Object.Destroy(shader); }
    }

    private static void CheckComponentLifecycle(OceanSimulationSettings settings, ComputeShader swe, ComputeShader apic, ComputeShader vox)
    {
        var obj = new GameObject("Component lifecycle check");
        obj.SetActive(false);
        var material = new Material(Shader.Find("Hidden/InternalErrorShader"));
        try
        {
            var grid = obj.AddComponent<OceanGridGenerator>();
            grid.resolution = 8;
            var fft = obj.AddComponent<FFTManager>();
            Set(fft, "settingsVersion", 1);
            Set(fft, "settings", new FftOceanSettings { resolution = 8 });
            Set(fft, "fftShader", Load("FFTSolver"));
            var manager = obj.AddComponent<SimulationManager>();
            Set(manager, "settingsVersion", 1);
            Set(manager, "settings", settings);
            Set(manager, "sweCS", swe); Set(manager, "apicCS", apic); Set(manager, "voxelizerCS", vox);
            Set(manager, "oceanGrid", grid); Set(manager, "fftOceanMaterial", material);
            manager.fftOcean = fft; manager.trackTarget = obj.transform;
            obj.SetActive(true);
            var renderers = obj.GetComponentsInChildren<MeshRenderer>();
            Require(renderers.Length == 3 && renderers[0].sharedMaterial != material,
                "Grid must use the session's material copy.");
            manager.enabled = false;
            Require(!renderers[0].enabled, "Released buffers are still being rendered.");
            manager.enabled = true;
            Require(renderers[0].enabled && Get<OceanSimulation>(manager, "simulation") != null,
                "Re-enabling the component did not recreate its session.");
            obj.SetActive(false);
        }
        finally { UnityEngine.Object.Destroy(obj); UnityEngine.Object.Destroy(material); }
    }

    private static ComputeShader Load(string name)
    {
        string path = name switch
        {
            "APICSolver" => "Assets/Main/Solvers/APIC/APICSolver.compute",
            "SWESolver" => "Assets/Main/Solvers/SWE/SWESolver.compute",
            "FFTSolver" => "Assets/Main/Solvers/FFT/FFTSolver.compute",
            "Voxelizer" => "Assets/Main/Rendering/Voxelization/Voxelizer.compute",
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown compute shader")
        };
        return AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
    }
    private static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(target);
    private static void Set(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
    private static void Invoke(object target, string name) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, null);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}

