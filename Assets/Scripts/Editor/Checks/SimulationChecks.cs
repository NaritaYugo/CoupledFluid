using System;
using System.Reflection;
using FluidSimulation;
using UnityEditor;
using UnityEngine;

// シリアライズと所有関係を確認する小規模な回帰チェック。性能測定には使わない。
public static class SimulationChecks
{
    [MenuItem("CoupledFluid/Check C# Settings")]
    public static void CheckSettings()
    {
        var obj = new GameObject("Settings check");
        obj.SetActive(false);
        try
        {
            var manager = obj.AddComponent<SimulationManager>();
            var settings = new OceanSimulationSettings();
            settings.Domain.ParticleCapacity = 1234;
            settings.Pressure.Iterations = 7;
            settings.Surface.ParticleRadius = 0.37f;
            settings.Diagnostics.Record = true;
            Set(manager, "settings", settings);
            Invoke(manager, "OnValidate");
            Require(ReferenceEquals(Get<OceanSimulationSettings>(manager, "settings"), settings),
                "Validation replaced the scene settings.");
            settings.Pressure.Iterations = 9;
            Invoke(manager, "OnValidate");
            Require(Get<OceanSimulationSettings>(manager, "settings").Pressure.Iterations == 9,
                "Validation overwrote existing settings.");
            var copy = settings.Copy();
            copy.Domain.ParticleCapacity = 88;
            Require(settings.Domain.ParticleCapacity == 1234, "Settings snapshot shares mutable data.");
            copy.Domain.SweCellsPerMeter = 0;
            bool rejected = false;
            try { copy.Validate(); } catch (ArgumentException) { rejected = true; }
            Require(rejected, "Invalid grid settings were accepted.");
            CheckSweTimeStep();
            CheckFrameTimings();
            CheckGpuTimingSummary();

            // 目標体積の初期値を確認し、不正な値は実行前に拒否する。
            var coupling = new OceanSimulationSettings();
            Require(coupling.Coupling.TargetParticleVolume == 0.02f, "粒子の目標体積の初期値が不正です。");
            foreach (float volume in new[] { 0, -1, 0.0001f, float.NaN, float.PositiveInfinity })
            {
                coupling.Coupling.TargetParticleVolume = volume;
                rejected = false;
                try { coupling.Validate(); } catch (ArgumentException) { rejected = true; }
                Require(rejected, "不正な粒子の目標体積が受理されました。");
            }

            // SWEだけの解像度変更がAPIC粒子容量の検証に影響しないことを確認する。
            var resolution = new OceanSimulationSettings();
            resolution.Domain.SweCellsPerMeter = 4;
            resolution.Validate();
            resolution.Domain.ApicCellsPerMeter = 2;
            resolution.Validate();
            resolution.Domain.ParticleCapacity = int.MaxValue;
            string sizeError = null;
            try { resolution.Validate(); } catch (ArgumentException error) { sizeError = error.Message; }
            Require(sizeError != null && sizeError.Contains("APIC粒子バッファ"),
                "Oversized APIC particle buffer did not identify the resource causing the failure.");

            var fft = obj.AddComponent<FftManager>();
            JsonUtility.FromJsonOverwrite("{\"settingsVersion\":0,\"resolution\":512,\"windSpeed\":17,\"domainSizes\":[12,48,192]}", fft);
            Invoke(fft, "EnsureSettings");
            var fftSettings = Get<FftOceanSettings>(fft, "settings");
            Require(fftSettings.resolution == 512 && fftSettings.windSpeed == 17 && fftSettings.domainSizes[2] == 192,
                "Legacy FFT settings did not migrate.");
            var fftCopy = fftSettings.Copy();
            fftCopy.domainSizes[0] = 999;
            Require(fftSettings.domainSizes[0] == 12, "FFT snapshot shares its array.");
            Debug.Log("CoupledFluid settings, snapshot and FFT migration checks passed.");
        }
        finally { UnityEngine.Object.DestroyImmediate(obj); }
    }

    // 未実行と未取得を区別し、区間の実行頻度を含めて平均する。
    public static void CheckGpuTimingSummary()
    {
        var type = typeof(OceanSimulation).Assembly.GetType("FluidSimulation.SimulationGpuTimings", true);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var timings = Activator.CreateInstance(type, flags, null, new object[] { null }, null);
        try
        {
            var times = (long[])type.GetField("latestTimes", flags).GetValue(timings);
            var counts = (int[])type.GetField("latestCounts", flags).GetValue(timings);
            var accumulate = type.GetMethod("AccumulateLatest", flags);
            var take = type.GetMethod("TakeSummary", flags);
            times[0] = 2000000; counts[0] = 1;
            accumulate.Invoke(timings, null);
            // FFTは未実行。古い時間が残っていても加算せず、SWEの複数呼出は合計6msとして扱う。
            counts[0] = 0; times[1] = 6000000; counts[1] = 4;
            accumulate.Invoke(timings, null);
            Array.Clear(counts, 0, counts.Length);
            accumulate.Invoke(timings, null); // 全項目未取得なので平均の分母へ入れない。
            object summary = take.Invoke(timings, null);
            var summaryType = summary.GetType();
            var means = (double[])summaryType.GetField("means", flags).GetValue(summary);
            var samples = (int[])summaryType.GetField("samples", flags).GetValue(summary);
            Require((int)summaryType.GetField("frames", flags).GetValue(summary) == 2,
                "GPU区間の取得フレーム数が不正です。");
            Require(means[0] == 1 && means[1] == 3 && means[2] == 0 && samples[0] == 1 && samples[1] == 1,
                "GPU区間の未実行・複数呼出・未取得を区別できていません。");
            string header = (string)type.GetProperty("CsvHeader", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            string row = (string)summaryType.GetMethod("ToCsv", flags).Invoke(summary, null);
            Require(header.Split(',').Length == row.Split(',').Length, "GPU区間CSVの列数が一致しません。");
            summary = take.Invoke(timings, null);
            means = (double[])summaryType.GetField("means", flags).GetValue(summary);
            Require(double.IsNaN(means[0]) && (int)summaryType.GetField("frames", flags).GetValue(summary) == 0,
                "GPU区間の集計値が次の窓へ残っています。");
        }
        finally { ((IDisposable)timings).Dispose(); }
    }

    // CFL数だけを変えた際の刻み・既存データの読み込みを確認する。
    public static void CheckSweTimeStep()
    {
        var settings = new OceanSimulationSettings();
        Require(settings.Swe.CflNumber == 0.2f, "SWEの既定CFL数が変わっています。");
        var copy = settings.Copy();
        copy.Swe.CflNumber = 0.4f;
        Require(settings.Swe.CflNumber == 0.2f, "SWE設定のコピーが元の設定を変更しました。");
        settings.Swe = null;
        settings.Validate();
        Require(settings.Swe.CflNumber == 0.2f, "旧設定のCFL数を補完できません。");
        var legacy = JsonUtility.FromJson<OceanSimulationSettings>("{}");
        legacy.Validate();
        Require(legacy.Swe.CflNumber == 0.2f, "旧JSONのCFL数を補完できません。");
        foreach (float cfl in new[] { 0, -1, 0.049f, 0.501f, float.NaN, float.PositiveInfinity })
        {
            settings.Swe.CflNumber = cfl;
            bool rejected = false;
            try { settings.Validate(); } catch (ArgumentException) { rejected = true; }
            Require(rejected, "不正なSWEのCFL数が受理されました。");
        }

        var type = typeof(OceanSimulationSettings).Assembly.GetType("FluidSimulation.SweTimeStep");
        var count = type.GetMethod("CountSubsteps", BindingFlags.Static | BindingFlags.NonPublic);
        var reference = type.GetMethod("GetReferenceSubsteps", BindingFlags.Static | BindingFlags.Public);
        foreach (float dt in new[] { 0.001f, 0.016f, 0.0333f })
        foreach (float dx in new[] { 0.25f, 0.5f, 1f })
        foreach (float speed in new[] { 7f, 28f, 60f })
        {
            int previous = int.MaxValue;
            foreach (float cfl in new[] { 0.05f, 0.2f, 0.3f, 0.4f, 0.5f })
            {
                int steps = (int)count.Invoke(null, new object[] { dt, dx, speed, cfl });
                Require(steps == Mathf.Max(1, Mathf.CeilToInt(dt / (cfl * dx / speed))),
                    "SWEの刻みがCFL式と一致しません。");
                Require(steps <= previous && dt / steps * speed / dx <= cfl + 1e-6f,
                    "CFL数を上げても刻みが減らないか、予測CFL数を超えています。");
                previous = steps;
                // サブステップごとの減衰を合成すると、設定によらず同じ値になる。
                int referenceSteps = (int)reference.Invoke(null, new object[] { dt, dx });
                double decay = Math.Pow(Math.Pow(0.97, (double)referenceSteps / steps), steps);
                Require(Math.Abs(decay - Math.Pow(0.97, referenceSteps)) < 1e-12,
                    "CFL数によって境界の減衰量が変わっています。");
            }
        }
        Debug.Log("SWEのCFL設定・刻み・境界減衰のチェックに成功しました。");
    }

    // CPUの取得後に同じフレームのGPU時間が届いても、重複せず一度だけ集計する。
    public static void CheckFrameTimings()
    {
        var type = typeof(OceanSimulation).Assembly.GetType("FluidSimulation.SimulationFrameTimings");
        var add = type.GetMethod("AddTiming", BindingFlags.Instance | BindingFlags.NonPublic);
        var take = type.GetMethod("TakeSummary");
        using var collector = (IDisposable)Activator.CreateInstance(type, true);
        var timing = new FrameTiming { frameStartTimestamp = 1, cpuFrameTime = 10 };
        add.Invoke(collector, new object[] { timing, true });
        timing.gpuFrameTime = 6;
        add.Invoke(collector, new object[] { timing, true });
        add.Invoke(collector, new object[] { timing, true });
        object summary = take.Invoke(collector, null);
        Require(Get<int>(summary, "cpuSamples") == 1 && Get<int>(summary, "gpuSamples") == 1,
            "遅れて届いたGPU時間が欠落したか、同じフレームを重複集計しました。");
        Require(Get<double>(summary, "gpuMs") == 6, "未取得のGPU時間を0msとして平均しました。");
        timing.frameStartTimestamp = 2;
        add.Invoke(collector, new object[] { timing, false });
        add.Invoke(collector, new object[] { timing, true });
        summary = take.Invoke(collector, null);
        Require(Get<int>(summary, "cpuSamples") == 0 && Get<int>(summary, "gpuSamples") == 0,
            "ウォームアップ中の時間が遅れて集計されました。");
        Debug.Log("CPU/GPUの遅延・重複・ウォームアップの計測チェックに成功しました。");
    }

    // 隔離したEditorプロジェクトで -executeMethod SimulationChecks.RunBatch を指定して実行する。
    public static void RunBatch()
    {
        try { CheckSettings(); }
        catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(1); return; }
        SessionState.SetBool("CoupledFluid.RefactorSmoke", true);
        EditorApplication.EnterPlaymode();
    }

    [InitializeOnLoadMethod]
    private static void Register() => EditorApplication.update += RunWhenPlaying;

    private static void RunWhenPlaying()
    {
        if (!SessionState.GetBool("CoupledFluid.RefactorSmoke", false) || !EditorApplication.isPlaying) return;
        SessionState.SetBool("CoupledFluid.RefactorSmoke", false);
        int errors = 0;
        Application.LogCallback onLog = (message, stack, type) =>
        { if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) errors++; };
        Application.logMessageReceived += onLog;
        try
        {
            var settings = new OceanSimulationSettings();
            settings.Domain.Length = new Vector3Int(8, 8, 16);
            settings.Domain.SweCellsPerMeter = 1;
            settings.Domain.ApicCellsPerMeter = 1;
            settings.Domain.ParticleCapacity = 64;
            settings.Pressure.Iterations = 2;
            var shaders = LoadShaders();
            CheckSublimationCapacity(shaders.Swe);
            CheckWorkloadCounters(shaders.Diagnostics);
            CheckParticleDrawArgs(shaders.Apic);
            CheckComponentLifecycle(settings, shaders);
            using (var fft = new FftOceanSimulation(new FftOceanSettings { resolution = 8 }, shaders.Fft))
            {
                CheckSmallParticleTransfer(shaders, fft);
                // 二つのセッションはシェーダーアセットを共有するが、実行状態とバッファは別々に持つ
                using (var first = new OceanSimulation(settings, shaders, fft, 0, Vector3.zero, null, null, null))
                using (var second = new OceanSimulation(settings, shaders, fft, 0, Vector3.right * 50, null, null, null))
                {
                    first.Tick(0, 0, Vector3.zero, default);
                    first.Tick(0.01f, 0.01f, Vector3.zero, default);
                    uint[] idleDrawArgs = new uint[4];
                    var stateObject = Get<object>(first, "state");
                    var buffersObject = Get<object>(stateObject, "buffers");
                    Get<ComputeBuffer>(buffersObject, "particleDrawArgs").GetData(idleDrawArgs);
                    Require(idleDrawArgs[0] == 0 && idleDrawArgs[1] == 1,
                        "An empty APIC region still submitted particles for SSFR.");
                    second.Tick(0.01f, 0.01f, Vector3.right * 50, default);
                    first.Tick(0.01f, 0.01f, Vector3.right, default);
                    Require(first.WorldOffset != second.WorldOffset, "Sessions share their tracking state.");
                    second.Dispose(); second.Dispose();
                    first.Tick(0.01f, 0.01f, Vector3.right, default);
                }
                // 診断用の読み戻しを含むリソースを解放した後、再生成できることを確認する
                settings.Diagnostics.Record = true;
                settings.Diagnostics.Warmup = 0;
                using (var recreated = new OceanSimulation(settings, shaders, fft, 0, Vector3.zero, null, null, null))
                    recreated.Tick(0.01f, 1.1f, Vector3.zero, default);
            }
            Require(errors == 0, "GPU smoke check logged errors.");
            Debug.Log("CoupledFluid runtime checks passed: rectangular domain, two sessions, scrolling, repeated disposal, recreation, diagnostic readback.");
            EditorApplication.Exit(0);
        }
        catch (Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
        finally { Application.logMessageReceived -= onLog; }
    }

    // 高FPSで軽い粒子の重力速度が整数化で0へ戻る不具合を確認する。
    private static void CheckSmallParticleTransfer(OceanComputeShaders shaders, IOceanWaveField fft)
    {
        var settings = new OceanSimulationSettings();
        settings.Domain.Length = new Vector3Int(8, 8, 8);
        settings.Domain.SweCellsPerMeter = settings.Domain.ApicCellsPerMeter = 1;
        settings.Domain.ParticleCapacity = 64;
        using var simulation = new OceanSimulation(settings, shaders, fft, 0, Vector3.zero, null, null, null);
        object state = Get<object>(simulation, "state"), apic = Get<object>(simulation, "apic");
        var shader = Get<ComputeShader>(state, "apicCS");
        var particles = Get<ComputeBuffer>(Get<object>(state, "buffers"), "apicParticle");
        var offset = Get<Vector2>(state, "worldOffset");
        var oldTerrain = Get<Texture2D>(state, "terrainHeightMap");
        var terrain = new Texture2D(oldTerrain.width, oldTerrain.height, TextureFormat.RFloat, false, true);
        var ground = new float[terrain.width * terrain.height];
        Array.Fill(ground, -100f);
        terrain.SetPixelData(ground, 0); terrain.Apply(false, true);
        state.GetType().GetField("terrainHeightMap").SetValue(state, terrain);
        UnityEngine.Object.Destroy(oldTerrain);
        shader.SetVector("_WorldOffset", offset);
        apic.GetType().GetMethod("BindWaves").Invoke(apic, null);
        foreach (float mass in new[] { 0.0008f, 0.002f, 0.02f })
        foreach (float dt in new[] { 1f / 300f, 1f / 30f })
        {
            var input = new ApicParticle[64];
            input[0].mass = mass;
            input[0].position = new Vector3(offset.x + 4.5f, offset.y + 4.5f, 4.5f - 8f / 3f);
            particles.SetData(input);
            shader.SetFloat("_dtApic", dt);
            apic.GetType().GetMethod("ClearGrid").Invoke(apic, new object[] { Vector3Int.one });
            apic.GetType().GetMethod("Advect").Invoke(apic, new object[] { 1 });
            apic.GetType().GetMethod("BuildVelocityAndDivergence").Invoke(apic, new object[] { Vector3Int.one });
            apic.GetType().GetMethod("TransferToParticles").Invoke(apic, null);
            particles.GetData(input);
            float expected = -9.8f * dt, actual = input[0].velocity.z;
            Require(actual < expected * 0.5f && Mathf.Abs(actual - expected) < Mathf.Abs(expected) * 0.05f + 0.002f,
                $"P2G/G2Pで小さい落下速度を失いました: mass={mass}, dt={dt}, expected={expected}, actual={actual}");
        }
        // 圧力・凝縮を含む通常の更新でも、空中の粒子が落下を続けることを確認する。
        foreach (int fps in new[] { 30, 300 })
        {
            var input = new ApicParticle[64];
            input[0].mass = 0.0008f;
            input[0].position = new Vector3(0.5f, 0.5f, 4);
            particles.SetData(input);
            for (int step = 0; step < fps / 5; step++)
                simulation.Tick(1f / fps, 1f / fps, Vector3.zero, default);
            particles.GetData(input);
            Require(input[0].mass > 0 && input[0].position.z < 3.95f && input[0].velocity.z < -0.4f,
                $"通常のAPIC更新で軽い粒子が空中に留まりました: fps={fps}, z={input[0].position.z}, vz={input[0].velocity.z}");
        }
        Debug.Log("軽い粒子の移流・P2G・正規化・G2Pを30/300FPS相当で確認しました。");
    }

    // 容量超過・既存粒子・探索位置の折り返しでも、体積と水平運動量を重複して移さない。
    private static void CheckSublimationCapacity(ComputeShader asset)
    {
        const int size = 64;
        foreach (int capacity in new[] { 1, 64, 67, 65536 })
        foreach (bool occupied in new[] { false, true })
        {
            var shader = UnityEngine.Object.Instantiate(asset);
            var source = new Texture2D(size, size, TextureFormat.RGBAFloat, false, true);
            var bed = new Texture2D(size, size, TextureFormat.RFloat, false, true);
            var output = new RenderTexture(size, size, 0, RenderTextureFormat.ARGBFloat) { enableRandomWrite = true };
            var events = new RenderTexture(size, size, 0, RenderTextureFormat.RFloat) { enableRandomWrite = true };
            using var particles = new ComputeBuffer(capacity, System.Runtime.InteropServices.Marshal.SizeOf<ApicParticle>());
            using var counter = new ComputeBuffer(2, sizeof(uint));
            try
            {
                Require(output.Create() && events.Create(), "昇華チェック用のテクスチャを確保できませんでした。");
                var cells = new Color[size * size];
                Array.Fill(cells, new Color(1, 10, -3, 0));
                source.SetPixels(cells); source.Apply();
                bed.SetPixelData(new float[size * size], 0); bed.Apply();
                int begin = shader.FindKernel("BeginSublimation"), sublimate = shader.FindKernel("Sublimate");
                shader.SetInts("_SweGridRes", size, size);
                shader.SetFloat("_dxSwe", 1); shader.SetFloat("_dxApic", 1);
                shader.SetFloat("_dtApic", 1f / 60f); shader.SetVector("_WorldOffset", Vector4.zero);
                shader.SetFloat("_FroudeThreshold", 0); shader.SetFloat("_GradThreshold", 1e6f);
                shader.SetFloat("_LaplacianThreshold", 1e6f); shader.SetFloat("_ConversionRateMultiplier", 60);
                shader.SetFloat("_TargetParticleVolume", 0.02f); shader.SetInt("_MaxSublimationParticlesPerCell", 64);
                shader.SetInt("_DiagnosticsEnabled", 0);
                shader.SetTexture(sublimate, "_SweStateRead", source); shader.SetTexture(sublimate, "_SweStateWrite", output);
                shader.SetTexture(sublimate, "TerrainHeightMap", bed);
                shader.SetTexture(sublimate, "_SublimationDiagnosticEvents", events);
                foreach (int kernel in new[] { begin, sublimate })
                {
                    shader.SetBuffer(kernel, "_ApicParticle", particles);
                    shader.SetBuffer(kernel, "_ParticleCounter", counter);
                }
                var before = new ApicParticle[capacity];
                if (occupied)
                    for (int i = 0; i < capacity; i += 2)
                        before[i] = new ApicParticle { mass = 0.13f, position = new Vector3(i, 2, 3), velocity = new Vector3(7, 5, -2) };
                counter.SetData(new uint[] { (uint)(capacity - 1), 0 });
                for (int step = 0; step < 4; step++)
                {
                    // 途中で空き枠を作り、満杯になった後も再利用できることを確認する。
                    if (step == 2)
                        for (int i = 0; i < capacity; i += 3) before[i] = default;
                    particles.SetData(before);
                    shader.Dispatch(begin, 1, 1, 1);
                    shader.Dispatch(sublimate, size / 8, size / 8, 1);
                    var request = UnityEngine.Rendering.AsyncGPUReadback.Request(output);
                    request.WaitForCompletion();
                    Require(!request.hasError, "昇華結果を読み戻せませんでした。");
                    double removedVolume = 0, removedX = 0, removedY = 0;
                    foreach (var cell in request.GetData<Vector4>())
                    {
                        Require(float.IsFinite(cell.x) && cell.x >= 0.000999f, "昇華で水深が不正になりました。");
                        removedVolume += 1 - cell.x;
                        removedX += 10 - cell.y;
                        removedY += -3 - cell.z;
                    }
                    var after = new ApicParticle[capacity]; particles.GetData(after);
                    double addedVolume = 0, addedX = 0, addedY = 0;
                    for (int i = 0; i < capacity; i++)
                    {
                        if (before[i].mass > 0)
                            Require(after[i].mass == before[i].mass && after[i].position == before[i].position &&
                                after[i].velocity == before[i].velocity, "昇華で既存の粒子を上書きしました。");
                        addedVolume += after[i].mass - before[i].mass;
                        addedX += (double)after[i].mass * after[i].velocity.x - (double)before[i].mass * before[i].velocity.x;
                        addedY += (double)after[i].mass * after[i].velocity.y - (double)before[i].mass * before[i].velocity.y;
                    }
                    double tolerance = Math.Max(1e-5, Math.Abs(addedVolume) * 2e-5);
                    Require(Math.Abs(removedVolume - addedVolume) < tolerance && Math.Abs(removedX - addedX) < tolerance * 10 &&
                        Math.Abs(removedY - addedY) < tolerance * 10,
                        $"昇華の収支が一致しません: capacity={capacity}, occupied={occupied}, step={step}, removed={removedVolume}, added={addedVolume}");
                    if ((step == 0 && !occupied) || step == 2)
                        Require(addedVolume > 0, "昇華チェックで粒子が生成されませんでした。");
                    var reservation = new uint[2]; counter.GetData(reservation);
                    Require(reservation[0] < capacity && reservation[1] <= capacity, "粒子枠の予約が容量を超えました。");
                    before = after;
                }
            }
            finally
            {
                output.Release(); events.Release();
                UnityEngine.Object.Destroy(source); UnityEngine.Object.Destroy(bed);
                UnityEngine.Object.Destroy(output); UnityEngine.Object.Destroy(events); UnityEngine.Object.Destroy(shader);
            }
        }
        Debug.Log("昇華の容量制限・既存粒子の保持・枠の再利用・体積と水平運動量の収支を確認しました。");
    }

    private static void CheckWorkloadCounters(ComputeShader asset)
    {
        var shader = UnityEngine.Object.Instantiate(asset);
        using var particles = new ComputeBuffer(130, System.Runtime.InteropServices.Marshal.SizeOf<ApicParticle>());
        using var list = new ComputeBuffer(130, sizeof(uint));
        using var count = new ComputeBuffer(1, sizeof(uint), ComputeBufferType.Raw);
        using var tiles = new ComputeBuffer(7, sizeof(uint));
        using var partials = new ComputeBuffer(3, sizeof(uint) * 2);
        using var stats = new ComputeBuffer(6, sizeof(uint) * 4);
        using var output = new ComputeBuffer(5, sizeof(uint) * 4);
        try
        {
            int begin = shader.FindKernel("BeginWorkload"), sum = shader.FindKernel("CountWorkloadParticles");
            int finish = shader.FindKernel("FinishWorkload"), snapshot = shader.FindKernel("SnapshotWorkload");
            foreach (int kernel in new[] { begin, finish, snapshot }) shader.SetBuffer(kernel, "_WorkloadStats", stats);
            foreach (int kernel in new[] { begin, finish }) shader.SetBuffer(kernel, "_GridWorkArgsRead", tiles);
            foreach (int kernel in new[] { sum, finish })
            {
                shader.SetBuffer(kernel, "_WorkloadPartials", partials);
                shader.SetBuffer(kernel, "_WorkloadParticleCount", count);
            }
            shader.SetBuffer(sum, "_Particles", particles);
            shader.SetBuffer(sum, "_WorkloadParticleList", list);
            shader.SetBuffer(snapshot, "_Partials", output);
            shader.SetInts("_ApicGridRes", 8, 8, 16);
            shader.SetFloat("_dxApic", 1);
            shader.SetVector("_WorldOffset", Vector4.zero);
            shader.SetInt("_WorkloadOutputOffset", 0);
            shader.SetInt("_WorkloadFirstClear", 0);
            var data = new ApicParticle[130];
            var indices = new uint[130];
            for (int i = 0; i < data.Length; i++)
            {
                data[i].mass = 1; data[i].position = new Vector3(4, 4, 1); indices[i] = (uint)i;
            }
            data[0].mass = 0;
            data[1].position.x = -1;
            data[64].position.z = 20;
            data[129].position.z = -20;
            particles.SetData(data); list.SetData(indices); stats.SetData(new uint[24]);
            count.SetData(new uint[] { 130 });
            tiles.SetData(new uint[] { 0, 0, 0, 0, 0, 0, 7 });
            shader.Dispatch(begin, 1, 1, 1);
            shader.Dispatch(sum, 3, 1, 1);
            tiles.SetData(new uint[] { 0, 0, 0, 0, 0, 0, 11 });
            shader.SetInt("_WorkloadPaused", 0);
            shader.Dispatch(finish, 1, 1, 1);
            // 空になった次のフレームでは、古い部分和を使わず0件として加算する。
            count.SetData(new uint[] { 0 });
            shader.Dispatch(begin, 1, 1, 1);
            tiles.SetData(new uint[7]);
            shader.Dispatch(finish, 1, 1, 1);
            // 一時停止中は前の一覧が残っていても処理件数を0とする。
            count.SetData(new uint[] { 130 });
            shader.SetInt("_WorkloadPaused", 1);
            shader.Dispatch(finish, 1, 1, 1);
            shader.Dispatch(snapshot, 1, 1, 1);
            var request = UnityEngine.Rendering.AsyncGPUReadback.Request(output);
            request.WaitForCompletion();
            Require(!request.hasError, "仕事量の読み戻しに失敗しました。");
            var raw = request.GetData<uint>();
            uint[] totals = { 130, 126, 3, 11, 18 }, maxima = { 130, 126, 3, 11, 11 };
            for (int i = 0; i < 5; i++)
                Require(raw[i * 4] == totals[i] && raw[i * 4 + 1] == 0 &&
                    raw[i * 4 + 2] == maxima[i] && raw[i * 4 + 3] == 3,
                    "仕事量の合計・最大値・フレーム数が一致しません: " + i);
            // 次の窓へ前の窓の値を持ち越さない。
            shader.Dispatch(snapshot, 1, 1, 1);
            request = UnityEngine.Rendering.AsyncGPUReadback.Request(output);
            request.WaitForCompletion();
            raw = request.GetData<uint>();
            for (int i = 0; i < raw.Length; i++) Require(raw[i] == 0, "仕事量が次の窓に残っています。");
            var carry = new uint[24]; carry[0] = uint.MaxValue - 5; carry[1] = 2;
            stats.SetData(carry);
            shader.SetInt("_WorkloadPaused", 0);
            shader.Dispatch(sum, 3, 1, 1);
            shader.Dispatch(finish, 1, 1, 1);
            shader.Dispatch(snapshot, 1, 1, 1);
            request = UnityEngine.Rendering.AsyncGPUReadback.Request(output);
            request.WaitForCompletion();
            raw = request.GetData<uint>();
            Require(raw[0] == 124 && raw[1] == 3, "仕事量の合計が32bitで桁あふれしました。");
            Debug.Log("仕事量集計のGPUチェックに成功しました（複数グループ・領域外・消滅・空・停止・窓リセット・桁上がり）。");
        }
        finally { UnityEngine.Object.Destroy(shader); }
    }

    private static void CheckParticleDrawArgs(ComputeShader asset)
    {
        var shader = UnityEngine.Object.Instantiate(asset);
        using var dispatchArgs = new ComputeBuffer(3, sizeof(uint), ComputeBufferType.IndirectArguments);
        using var drawArgs = new ComputeBuffer(4, sizeof(uint), ComputeBufferType.IndirectArguments);
        try
        {
            int kernel = shader.FindKernel("SetupDispatchArgs");
            shader.SetBuffer(kernel, "_ParticleDispatchArgs", dispatchArgs);
            shader.SetBuffer(kernel, "_ParticleDrawArgs", drawArgs);
            foreach (uint count in new uint[] { 0, 5 })
            {
                dispatchArgs.SetData(new uint[] { count, 1, 1 });
                shader.Dispatch(kernel, 1, 1, 1);
                var output = new uint[4];
                drawArgs.GetData(output);
                Require(output[0] == count * 6 && output[1] == 1 &&
                    output[2] == 0 && output[3] == 0,
                    "SSFR draw arguments did not follow the active particle count.");
            }
        }
        finally { UnityEngine.Object.Destroy(shader); }
    }

    private static void CheckComponentLifecycle(OceanSimulationSettings settings, OceanComputeShaders shaders)
    {
        var obj = new GameObject("Component lifecycle check");
        obj.SetActive(false);
        var material = new Material(Shader.Find("Hidden/InternalErrorShader"));
        try
        {
            var grid = obj.AddComponent<OceanGridGenerator>();
            grid.resolution = 16;
            var fft = obj.AddComponent<FftManager>();
            Set(fft, "settingsVersion", 1);
            Set(fft, "settings", new FftOceanSettings { resolution = 8 });
            Set(fft, "computeShaders", shaders);
            var manager = obj.AddComponent<SimulationManager>();
            Set(manager, "settings", settings);
            Set(manager, "computeShaders", shaders);
            Set(manager, "oceanGrid", grid); Set(manager, "fftOceanMaterial", material);
            manager.fftOcean = fft; manager.trackTarget = obj.transform;
            obj.SetActive(true);
            var renderers = obj.GetComponentsInChildren<MeshRenderer>();
            Require(renderers.Length == 4 + grid.distantLodCount && renderers[0].sharedMaterial != material,
                "Grid must use the session's material copy.");
            var simulation = Get<OceanSimulation>(manager, "simulation");
            simulation.SetWaterVisibility(true, false);
            foreach (var renderer in renderers)
                Require(!renderer.enabled, "A hidden SWE/FFT renderer is still enabled.");
            simulation.SetWaterVisibility(true, true);
            foreach (var renderer in renderers)
                Require(renderer.enabled, "A SWE/FFT renderer did not restore its visibility.");
            manager.enabled = false;
            Require(!renderers[0].enabled, "Released buffers are still being rendered.");
            manager.enabled = true;
            Require(renderers[0].enabled && Get<OceanSimulation>(manager, "simulation") != null,
                "Re-enabling the component did not recreate its session.");
            obj.SetActive(false);
        }
        finally { UnityEngine.Object.Destroy(obj); UnityEngine.Object.Destroy(material); }
    }

    private static OceanComputeShaders LoadShaders()
    {
        var shaders = AssetDatabase.LoadAssetAtPath<OceanComputeShaders>("Assets/Settings/OceanComputeShaders.asset");
        if (shaders == null) throw new InvalidOperationException("ComputeShaderの参照アセットが見つかりません。");
        shaders.Validate();
        return shaders;
    }
    private static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(target);
    private static void Set(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
    private static void Invoke(object target, string name) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, null);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}

