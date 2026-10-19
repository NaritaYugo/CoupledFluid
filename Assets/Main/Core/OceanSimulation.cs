using System;
using System.Runtime.InteropServices;
using UnityEngine;
namespace FluidSimulation
{
    /// <summary>一つのシミュレーションを管理する。時刻、追従位置、操作入力は呼び出し側から渡す。</summary>
    public sealed class OceanSimulation : IDisposable
    {
        private readonly SimulationState state;
        private readonly TerrainCapture terrain;
        private readonly SimulationDiagnostics diagnostics;
        private readonly OceanSurfaceRenderer renderer;
        private readonly ApicPressureSolver pressure;
        private readonly SweSolver swe;
        private readonly ApicSolver apic;
        private readonly FluidCoupling coupling;
        private bool disposed;
        public Vector2 WorldOffset => state.worldOffset;

        public OceanSimulation(OceanSimulationSettings settings, ComputeShader swe, ComputeShader apic,
        IOceanWaveField fft, LayerMask terrainMask, Vector3 initialPosition,
        Material surface, Material ocean, OceanGridGenerator grid)
        {
            settings.Validate();
            if (swe == null || apic == null)
                throw new ArgumentException("SWE and APIC compute shaders are required.");
            if (!SystemInfo.supportsComputeShaders) throw new NotSupportedException("Compute shaders are required.");
            state = new SimulationState(settings.Copy(), swe, apic, fft, terrainMask);
            try
            {
                state.worldOffset = new Vector2(initialPosition.x - state.sweGridRes.x * state.dxSwe * 0.5f,
                initialPosition.z - state.sweGridRes.y * state.dxSwe * 0.5f);
                terrain = new TerrainCapture(state);
                diagnostics = new SimulationDiagnostics(state);
                pressure = new ApicPressureSolver(state);
                this.swe = new SweSolver(state);
                this.apic = new ApicSolver(state);
                coupling = new FluidCoupling(state);
                renderer = new OceanSurfaceRenderer(state, surface, ocean, grid);
                InitializeBuffers();
                terrain.Initialize();
                BindBuffers();
                diagnostics.Initialize();
            }
            catch { Dispose(); throw; }
        }

        public void Tick(float deltaTime, float wallDeltaTime, Vector3 targetPosition, WaterInteraction interaction)
        {

            if (disposed) throw new ObjectDisposedException(nameof(OceanSimulation));
            if (deltaTime <= 0)
            {
                renderer.Render(false);
                return;
            }

            // 動的タイムステップの計算
            float dtApic = Mathf.Min(deltaTime, 0.0333f);
            float expected_max_depth = 50.0f;
            float expected_wave_speed = Mathf.Sqrt(9.81f * expected_max_depth);
            float expected_max_velocity = 15.0f;

            // 波の速度がセルを飛び越えない安全なSWEの最大タイムステップを算出
            float dtSwe_max = 0.20f * state.dxSwe / (expected_wave_speed + expected_max_velocity);
            int subSteps = Mathf.CeilToInt(dtApic / dtSwe_max);
            float dtSwe = dtApic / subSteps;
            diagnostics.RecordFrame(wallDeltaTime, dtApic, subSteps);

            // 追従・地形処理
            terrain.Update(targetPosition);

            ComputeShader[] shaders = { state.sweCS, state.apicCS };
            foreach (var cs in shaders)
            {
                cs.SetFloat("_dtSwe", dtSwe);
                cs.SetFloat("_dtApic", dtApic);
                cs.SetVector("_WorldOffset", state.worldOffset);
            }

            Vector2 mousePosSWE = interaction.Position;
            Vector2 mouseDirSWE = interaction.Velocity;
            int mouseActive = interaction.Active ? 1 : 0;

            state.sweCS.SetVector("_MousePos", mousePosSWE);
            state.sweCS.SetVector("_MouseDir", mouseDirSWE);
            state.sweCS.SetFloat("_MouseRadius", state.settings.Interaction.Radius);
            state.sweCS.SetFloat("_MouseForce", state.settings.Interaction.Force);
            state.sweCS.SetInt("_MouseActive", mouseActive);

            // --- スレッドグループ数の計算 ---
            Vector2Int tgSwe = (state.sweGridRes + new Vector2Int(7, 7)) / 8;
            Vector3Int tgApic = (new Vector3Int(state.apicGridRes.x, state.apicGridRes.z, state.apicGridRes.y) + new Vector3Int(7, 7, 7)) / 8;
            int tgParticles = (state.settings.Domain.ParticleCapacity + 63) / 64;

            // 連成の実行順には意味がある。新しい粒子は次のフレームで活動リストに入る。
            // 元のCompute Shaderの前提を保つため、このタイミングの変更は別のアルゴリズム変更として扱う。
            apic.BindWaves();
            swe.ClearTransfers(tgSwe);
            apic.ClearGrid(tgApic);
            apic.Advect(tgParticles);
            coupling.Condense();
            swe.ApplyTransfersAndInteraction(tgSwe, mouseActive);
            swe.Advance(tgSwe, subSteps);
            coupling.Sublimate(tgSwe);
            apic.BuildVelocityAndDivergence(tgApic);
            pressure.Solve(tgApic);
            apic.TransferToParticles();

            renderer.Render();
            diagnostics.Capture(dtApic);
        }

        private void InitializeBuffers()
        {
            state.textures = new SimulationTextures(state.apicGridRes, state.sweGridRes);
            state.buffers.apicParticle = new ComputeBuffer(state.settings.Domain.ParticleCapacity, Marshal.SizeOf(typeof(APICParticle)), ComputeBufferType.Default);

            state.buffers.particleCounter = new ComputeBuffer(1, sizeof(uint));
            state.buffers.particleCounter.SetData(new uint[] { 0 });

            APICParticle[] emptyParticles = new APICParticle[state.settings.Domain.ParticleCapacity];
            state.buffers.apicParticle.SetData(emptyParticles);

            state.buffers.activeParticleList = new ComputeBuffer(state.settings.Domain.ParticleCapacity, sizeof(uint), ComputeBufferType.Append);
            state.buffers.activeParticleCount = new ComputeBuffer(1, sizeof(uint), ComputeBufferType.Raw);
            state.buffers.particleDispatchArgs = new ComputeBuffer(3, sizeof(uint), ComputeBufferType.IndirectArguments);
            state.buffers.particleDrawArgs = new ComputeBuffer(4, sizeof(uint), ComputeBufferType.IndirectArguments);
            state.buffers.particleDrawArgs.SetData(new uint[] { 0, 1, 0, 0 });
        }
        private void BindBuffers()
        {
            ComputeShader[] shaders = { state.sweCS, state.apicCS };
            foreach (var cs in shaders)
            {
                cs.SetInts("_SweGridRes", new int[] { state.sweGridRes.x, state.sweGridRes.y });
                cs.SetInts("_ApicGridRes", new int[] { state.apicGridRes.x, state.apicGridRes.z, state.apicGridRes.y });
                cs.SetFloat("_dxSwe", state.dxSwe);
                cs.SetFloat("_dxApic", state.dxApic);
            }

            state.sweCS.SetTexture(state.sweKernels.ClearIntermediates, "_DeltaHInt", state.textures.deltaH);
            state.sweCS.SetTexture(state.sweKernels.ClearIntermediates, "_DeltaHuInt", state.textures.deltaHu);
            state.sweCS.SetTexture(state.sweKernels.ClearIntermediates, "_DeltaHvInt", state.textures.deltaHv);
        }
        public void ApplyAppearance(Material surface, Material ocean)
        {
            if (disposed) throw new ObjectDisposedException(nameof(OceanSimulation));
            renderer.ApplyAppearance(surface, ocean);
        }

        public void SetWaterVisibility(bool apicVisible, bool oceanVisible)
        {
            if (disposed) throw new ObjectDisposedException(nameof(OceanSimulation));
            renderer.SetVisibility(apicVisible, oceanVisible);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            // 参照先のバッファを解放する前に、保留中の読み戻しを完了する。
            try { diagnostics?.Dispose(); }
            finally
            {
                pressure?.Dispose();
                renderer?.Dispose();
                terrain?.Dispose();
                state.Dispose();
            }
        }
    }
}
