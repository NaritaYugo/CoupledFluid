using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace FluidSimulation
{
    internal sealed partial class SimulationDiagnostics : IDisposable
    {
        private readonly SimulationState state;
        private readonly ComputeShader shaderAsset;
        public SimulationDiagnostics(SimulationState state, ComputeShader shaderAsset)
        {
            this.state = state;
            this.shaderAsset = shaderAsset;
        }
        private ComputeShader m_DiagnosticsShader;
        private ComputeBuffer m_DiagnosticPartials;
        private ComputeBuffer m_DiagnosticParticleEvents;
        private StreamWriter m_DiagnosticsWriter;
        private AsyncGPUReadbackRequest m_DiagnosticRequest;
        private bool m_DiagnosticReadbackPending;
        private int m_SweGroups, m_ParticleGroups, m_GridGroups;
        private int m_SweKernel, m_ParticleKernel, m_GridKernel;
        private int m_ClearEventsKernel, m_ProjectSumKernel;
        private int m_ActivityKernel, m_ActivityOffset;
        private SimulationFrameTimings m_FrameTimings;
        private int m_ShiftedFrames;
        private bool m_AllFramesFocused = true;
        private bool PhysicsDetails => state.settings.Diagnostics.Enabled && state.settings.Diagnostics.PhysicsDetails;
        private bool m_DiagnosticEventsActive;
        private double m_DiagnosticsStartedAt;
        private double m_DiagnosticWallTime, m_DiagnosticSimTime, m_DiagnosticSubsteps;
        private double m_SweMeasuredSpeed, m_SwePredictedSpeed, m_SweInputMargin, m_SweSampleAge;
        private double m_SwePredictedCourant;
        private readonly List<float> m_DiagnosticFrameTimes = new();
        private Vector2 m_ObservedWorldOffset;
        private bool m_GridShifted;
        private bool m_HasPreviousVolume;
        private double m_PreviousVolume;
        private DiagnosticWindow m_PendingWindow;
        private SimulationRecordingFile m_Recording;
        private float m_LastWallSeconds, m_LastSimulatedSeconds;
        private int m_LastSubsteps, m_LastFrame = -1, m_LastContextFrame = -1;
        private bool m_LastIncluded, m_Stopping;
        private WaterInteraction m_LastInteraction;
        public bool IsRecording => m_DiagnosticsWriter != null;
        public double RecordingSeconds => IsRecording ? Time.realtimeSinceStartupAsDouble - m_DiagnosticsStartedAt : 0;
        public string LastRecordingArchive { get; private set; }

        private struct DiagnosticWindow
        {
            public string utc;
            public double elapsedSeconds;
            public int frame;
            public double meanFrameMs, p95FrameMs, maxFrameMs;
            public double simulationRate, meanSweSubsteps;
            public double wallSeconds;
            public double measuredSpeed, predictedSpeed, inputMargin, sampleAge;
            public double predictedCourant;
            public Vector2 worldOffset;
            public bool gridShifted;
            public int frames, shiftedFrames, screenWidth, screenHeight;
            public bool focused;
            public float timeScale;
            public SimulationFrameTimings.Summary timings;
            public SimulationGpuTimings.Summary gpuStages;
        }

        public void Initialize()
        {
            try
            {
                m_DiagnosticsShader = UnityEngine.Object.Instantiate(shaderAsset);
                // 粒子スロットとSWEセルがそれぞれイベントを記録し、共有のアトミックカウンタを避ける
                // Unityでは記録を無効にした場合も、これらのリソースをバインドする必要がある
                m_DiagnosticParticleEvents = new ComputeBuffer(PhysicsDetails
                    ? state.settings.Domain.ParticleCapacity : 1, sizeof(float) * 2);
                state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "_SweDiagnosticEvents", state.textures.sweDiagnosticEvents);
                state.sweCS.SetTexture(state.sweKernels.ApplyCondensation, "_SweDiagnosticEvents", state.textures.sweDiagnosticEvents);
                state.sweCS.SetTexture(state.sweKernels.Sublimate, "_SublimationDiagnosticEvents", state.textures.sublimationDiagnosticEvents);
                state.apicCS.SetBuffer(state.apicKernels.Advect, "_ParticleDiagnosticEvents", m_DiagnosticParticleEvents);
                state.apicCS.SetBuffer(state.apicKernels.Condense, "_ParticleDiagnosticEvents", m_DiagnosticParticleEvents);
                state.sweCS.SetInt("_DiagnosticsEnabled", 0);
                state.apicCS.SetInt("_DiagnosticsEnabled", 0);

                m_SweGroups = (state.sweGridRes.x * state.sweGridRes.y + 255) / 256;
                m_ParticleGroups = (state.settings.Domain.ParticleCapacity + 255) / 256;
                m_GridGroups = (state.apicGridRes.x * state.apicGridRes.y * state.apicGridRes.z + 255) / 256;
                m_ActivityOffset = PhysicsDetails ? 2 * m_SweGroups + m_ParticleGroups + 2 * m_GridGroups : 0;
                m_WorkloadOffset = m_ActivityOffset + m_ParticleGroups + 1;
                m_DiagnosticPartials = new ComputeBuffer(m_WorkloadOffset + WorkloadMetricCount, sizeof(float) * 4);

                m_SweKernel = RequiredKernel.Find(m_DiagnosticsShader, "SumSwe");
                m_ParticleKernel = RequiredKernel.Find(m_DiagnosticsShader, "SumParticles");
                m_GridKernel = RequiredKernel.Find(m_DiagnosticsShader, "SumApicGrid");
                m_ClearEventsKernel = RequiredKernel.Find(m_DiagnosticsShader, "ClearEvents");
                m_ProjectSumKernel = RequiredKernel.Find(m_DiagnosticsShader, "SumProjectedGrid");
                m_ActivityKernel = RequiredKernel.Find(m_DiagnosticsShader, "SumParticleActivity");
                m_DiagnosticsShader.SetBuffer(m_ActivityKernel, "_GridWorkArgsRead", state.apicWork.Arguments);
                m_DiagnosticsShader.SetInts("_ApicGridRes", state.apicGridRes.x, state.apicGridRes.z, state.apicGridRes.y);
                m_DiagnosticsShader.SetFloat("_dxApic", state.dxApic);
                m_DiagnosticsShader.SetInts("_SweSize", state.sweGridRes.x, state.sweGridRes.y);
                // APICの計算グリッドは x、水平z、鉛直y の順に並ぶ
                m_DiagnosticsShader.SetInts("_ApicSize", state.apicGridRes.x, state.apicGridRes.z, state.apicGridRes.y);
                m_DiagnosticsShader.SetInt("_ParticleCapacity", state.settings.Domain.ParticleCapacity);
                m_DiagnosticsShader.SetInt("_SweGroupCount", m_SweGroups);
                m_DiagnosticsShader.SetInt("_ParticleGroupCount", m_ParticleGroups);
                m_DiagnosticsShader.SetFloat("_SweCellSize", state.dxSwe);
                m_DiagnosticsShader.SetFloat("_ApicCellSize", state.dxApic);
                InitializeWorkload();
                if (state.settings.Diagnostics.Record) StartRecording();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void StartRecording()
        {
            if (!state.settings.Diagnostics.Enabled) return;
            if (IsRecording) return;
            if (m_DiagnosticsShader == null) throw new InvalidOperationException("計測用ComputeShaderが初期化されていません。");
            try
            {
                ResetWindow();
                m_WorkloadStats.SetData(new uint[(WorkloadMetricCount + 1) * 4]);
                m_HasPreviousVolume = false;
                m_LastFrame = m_LastContextFrame = -1;
                m_DiagnosticsStartedAt = Time.realtimeSinceStartupAsDouble;
                m_ObservedWorldOffset = state.worldOffset;
                m_Recording = new SimulationRecordingFile(SimulationRecordingFile.BuildDirectory);
                m_DiagnosticsWriter = new StreamWriter(m_Recording.CsvPath, false) { AutoFlush = true };
                m_DiagnosticsWriter.WriteLine("utc,elapsed_s,frame,frame_mean_ms,frame_p95_ms,frame_max_ms,simulation_rate,swe_substeps_mean,swe_volume_m3,particle_volume_m3,total_volume_m3,volume_change_m3,live_particles,occupied_apic_cells,raw_grid_div_abs_mean_per_s,pressure_rhs_abs_mean,rhs_nonzero_cells,world_offset_x,world_offset_z,grid_shifted,projected_grid_div_abs_mean_per_s,pressure_residual_abs_mean,pressure_residual_to_rhs_ratio,swe_solver_delta_m3,swe_sponge_delta_m3,swe_clamp_delta_m3,particle_outflow_loss_m3,condensed_particle_m3,condensation_swe_gain_m3,sublimated_swe_loss_m3,accounted_volume_change_m3,unexplained_volume_change_m3,pressure_solver,pressure_iterations,swe_measured_speed_mean_m_s,swe_predicted_speed_mean_m_s,swe_input_margin_mean_m_s,swe_sample_age_mean_s,active_apic_tiles,total_apic_tiles,physics_details,apic_grid_particles,ballistic_particles,above_apic_particles,below_apic_particles,window_frames,grid_shift_frames,window_wall_s,cpu_frame_mean_ms,gpu_frame_mean_ms,gpu_frame_p95_ms,cpu_main_thread_mean_ms,cpu_render_thread_mean_ms,cpu_present_wait_mean_ms,cpu_timing_samples,gpu_timing_samples,screen_width,screen_height,all_frames_focused,time_scale,swe_cfl_number,swe_predicted_courant_mean," + SimulationGpuTimings.CsvHeader + "," + WorkloadCsvHeader);
                state.gpuTimings.Start();
                m_FrameTimings = new SimulationFrameTimings();
                WriteRunInfo(m_Recording.InfoPath);
                Debug.Log("CoupledFluid 計測開始: " + m_Recording.CsvPath);
            }
            catch (Exception error)
            {
                Debug.LogError("CoupledFluid baseline recording could not start: " + error.Message);
                m_DiagnosticsWriter?.Dispose();
                m_DiagnosticsWriter = null;
                m_Recording?.Dispose();
                m_Recording = null;
                m_FrameTimings?.Dispose();
                m_FrameTimings = null;
                state.gpuTimings.Stop();
                throw;
            }
        }

        public void RecordFrame(float wallSeconds, float simulatedSeconds, int sweSubsteps, SweTimeStep timeStep,
            WaterInteraction interaction = default)
        {
            if (m_DiagnosticsWriter == null) return;
            bool shifted = state.worldOffset != m_ObservedWorldOffset;
            m_ObservedWorldOffset = state.worldOffset;
            bool warmedUp = Time.realtimeSinceStartupAsDouble - m_DiagnosticsStartedAt >= state.settings.Diagnostics.Warmup;
            m_FrameTimings.Capture(warmedUp);
            state.gpuTimings.Capture(warmedUp && wallSeconds > 0);
            m_LastWallSeconds = wallSeconds;
            m_LastSimulatedSeconds = simulatedSeconds;
            m_LastSubsteps = sweSubsteps;
            m_LastInteraction = interaction;
            m_LastFrame = Time.frameCount;
            m_LastIncluded = warmedUp && wallSeconds > 0;
            if (!warmedUp) return;

            if (wallSeconds <= 0.0f) return;

            if (PhysicsDetails && !m_DiagnosticEventsActive)
            {
                try
                {
                    m_DiagnosticsShader.SetTexture(m_ClearEventsKernel, "_SweEvents", state.textures.sweDiagnosticEvents);
                    m_DiagnosticsShader.SetTexture(m_ClearEventsKernel, "_SublimationEvents", state.textures.sublimationDiagnosticEvents);
                    m_DiagnosticsShader.SetBuffer(m_ClearEventsKernel, "_ParticleEvents", m_DiagnosticParticleEvents);
                    m_DiagnosticsShader.Dispatch(m_ClearEventsKernel, Mathf.Max(m_SweGroups, m_ParticleGroups), 1, 1);
                    state.sweCS.SetInt("_DiagnosticsEnabled", 1);
                    state.apicCS.SetInt("_DiagnosticsEnabled", 1);
                    m_DiagnosticEventsActive = true;
                }
                catch (Exception error)
                {
                    Debug.LogError("CoupledFluid baseline counters could not start: " + error.Message);
                    throw;
                }
            }

            m_DiagnosticWallTime += wallSeconds;
            m_DiagnosticSimTime += simulatedSeconds;
            m_DiagnosticSubsteps += sweSubsteps;
            if (sweSubsteps > 0)
            {
                m_SweMeasuredSpeed += timeStep.MeasuredSignalSpeed;
                m_SwePredictedSpeed += timeStep.PredictedSignalSpeed;
                m_SweInputMargin += timeStep.InputSpeedMargin;
                m_SweSampleAge += timeStep.SampleAge;
                // 非同期観測に基づく予測値。実際の全サブステップの最大CFL数ではない。
                m_SwePredictedCourant += simulatedSeconds / sweSubsteps * timeStep.PredictedSignalSpeed / state.dxSwe;
            }
            m_DiagnosticFrameTimes.Add(wallSeconds * 1000.0f);
            m_GridShifted |= shifted;
            if (shifted) m_ShiftedFrames++;
            m_AllFramesFocused &= Application.isFocused;
        }

        // PlayerのLateUpdateによるカメラ追従・ズームが済んだ状態を、同じフレームに追記する。
        public void RecordContext(SimulationRecordingContext context)
        {
            if (!IsRecording || m_LastFrame != Time.frameCount || m_LastContextFrame == m_LastFrame) return;
            m_Recording.Record(context, m_LastFrame, RecordingSeconds, m_LastWallSeconds,
                m_LastSimulatedSeconds, m_LastSubsteps, m_LastIncluded, m_LastInteraction, state.worldOffset);
            m_LastContextFrame = m_LastFrame;
        }

        private void ResetWindow()
        {
            m_DiagnosticWallTime = m_DiagnosticSimTime = m_DiagnosticSubsteps = 0;
            m_SweMeasuredSpeed = m_SwePredictedSpeed = m_SweInputMargin = m_SweSampleAge = 0;
            m_SwePredictedCourant = 0;
            m_DiagnosticFrameTimes.Clear();
            m_GridShifted = false;
            m_ShiftedFrames = 0;
            m_AllFramesFocused = true;
        }

        public void Capture(bool force = false)
        {
            if (m_DiagnosticsWriter == null) return;

            if (m_DiagnosticReadbackPending)
            {
                if (!m_DiagnosticRequest.done) return;
                try
                {
                    WriteCompletedDiagnostics();
                }
                catch (Exception error)
                {
                    Debug.LogError("CoupledFluid baseline readback failed: " + error.Message);
                    throw;
                }
            }

            if ((!force && m_DiagnosticWallTime < state.settings.Diagnostics.Interval) || m_DiagnosticFrameTimes.Count == 0)
                return;

            using var gpuTiming = state.gpuTimings.Measure(SimulationGpuTimings.Stage.Diagnostics);
            try
            {
                var frames = m_DiagnosticFrameTimes.ToArray();
                Array.Sort(frames);
                double totalMs = 0.0;
                foreach (float frameMs in frames) totalMs += frameMs;
                m_PendingWindow = new DiagnosticWindow
                {
                    utc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                    elapsedSeconds = Time.realtimeSinceStartupAsDouble - m_DiagnosticsStartedAt,
                    frame = Time.frameCount,
                    meanFrameMs = totalMs / frames.Length,
                    p95FrameMs = frames[Mathf.CeilToInt(frames.Length * 0.95f) - 1],
                    maxFrameMs = frames[frames.Length - 1],
                    simulationRate = m_DiagnosticSimTime / m_DiagnosticWallTime,
                    meanSweSubsteps = m_DiagnosticSubsteps / frames.Length,
                    wallSeconds = m_DiagnosticWallTime,
                    measuredSpeed = m_SweMeasuredSpeed / frames.Length,
                    predictedSpeed = m_SwePredictedSpeed / frames.Length,
                    inputMargin = m_SweInputMargin / frames.Length,
                    sampleAge = m_SweSampleAge / frames.Length,
                    predictedCourant = m_SwePredictedCourant / frames.Length,
                    worldOffset = state.worldOffset,
                    gridShifted = m_GridShifted,
                    frames = frames.Length, shiftedFrames = m_ShiftedFrames,
                    screenWidth = Screen.width, screenHeight = Screen.height,
                    focused = m_AllFramesFocused, timeScale = Time.timeScale,
                    timings = m_FrameTimings.TakeSummary(),
                    gpuStages = state.gpuTimings.TakeSummary()
                };

                if (PhysicsDetails) CapturePhysics();

                m_DiagnosticsShader.SetVector("_WorldOffset", state.worldOffset);
                m_DiagnosticsShader.SetInt("_OutputOffset", m_ActivityOffset);
                m_DiagnosticsShader.SetBuffer(m_ActivityKernel, "_Particles", state.buffers.apicParticle);
                m_DiagnosticsShader.SetBuffer(m_ActivityKernel, "_Partials", m_DiagnosticPartials);
                m_DiagnosticsShader.Dispatch(m_ActivityKernel, m_ParticleGroups, 1, 1);

                SnapshotWorkload();
                m_DiagnosticRequest = AsyncGPUReadback.Request(m_DiagnosticPartials);
                m_DiagnosticReadbackPending = true;
                ResetWindow();
            }
            catch (Exception error)
            {
                Debug.LogError("CoupledFluid baseline sample failed: " + error.Message);
                throw;
            }
        }

        private void CapturePhysics()
        {
            m_DiagnosticsShader.SetInt("_OutputOffset", 0);
            m_DiagnosticsShader.SetTexture(m_SweKernel, "_SweState", state.textures.sweStateRead);
            m_DiagnosticsShader.SetTexture(m_SweKernel, "_SweEvents", state.textures.sweDiagnosticEvents);
            m_DiagnosticsShader.SetTexture(m_SweKernel, "_SublimationEvents", state.textures.sublimationDiagnosticEvents);
            m_DiagnosticsShader.SetBuffer(m_SweKernel, "_Partials", m_DiagnosticPartials);
            m_DiagnosticsShader.Dispatch(m_SweKernel, m_SweGroups, 1, 1);

            m_DiagnosticsShader.SetInt("_OutputOffset", 2 * m_SweGroups);
            m_DiagnosticsShader.SetBuffer(m_ParticleKernel, "_Particles", state.buffers.apicParticle);
            m_DiagnosticsShader.SetBuffer(m_ParticleKernel, "_ParticleEvents", m_DiagnosticParticleEvents);
            m_DiagnosticsShader.SetBuffer(m_ParticleKernel, "_Partials", m_DiagnosticPartials);
            m_DiagnosticsShader.Dispatch(m_ParticleKernel, m_ParticleGroups, 1, 1);

            m_DiagnosticsShader.SetInt("_OutputOffset", 2 * m_SweGroups + m_ParticleGroups);
            m_DiagnosticsShader.SetTexture(m_GridKernel, "_GridMass", state.textures.cellMass);
            m_DiagnosticsShader.SetTexture(m_GridKernel, "_GridCellType", state.textures.pressureCellType);
            m_DiagnosticsShader.SetTexture(m_GridKernel, "_RawDivergence", state.textures.rawDivergence);
            m_DiagnosticsShader.SetTexture(m_GridKernel, "_PressureRhs", state.textures.divergence);
            m_DiagnosticsShader.SetBuffer(m_GridKernel, "_Partials", m_DiagnosticPartials);
            m_DiagnosticsShader.Dispatch(m_GridKernel, m_GridGroups, 1, 1);

            m_DiagnosticsShader.SetInt("_OutputOffset", 2 * m_SweGroups + m_ParticleGroups + m_GridGroups);
            m_DiagnosticsShader.SetTexture(m_ProjectSumKernel, "_GridMass", state.textures.cellMass);
            m_DiagnosticsShader.SetTexture(m_ProjectSumKernel, "_GridCellType", state.textures.pressureCellType);
            m_DiagnosticsShader.SetTexture(m_ProjectSumKernel, "_ProjectedFaceX", state.textures.xVelocity);
            m_DiagnosticsShader.SetTexture(m_ProjectSumKernel, "_ProjectedFaceY", state.textures.yVelocity);
            m_DiagnosticsShader.SetTexture(m_ProjectSumKernel, "_ProjectedFaceZ", state.textures.zVelocity);
            m_DiagnosticsShader.SetTexture(m_ProjectSumKernel, "_LinearResidual", state.pressureResidual);
            m_DiagnosticsShader.SetBuffer(m_ProjectSumKernel, "_Partials", m_DiagnosticPartials);
            m_DiagnosticsShader.Dispatch(m_ProjectSumKernel, m_GridGroups, 1, 1);
        }

        private void WriteCompletedDiagnostics()
        {
            m_DiagnosticReadbackPending = false;
            if (m_DiagnosticRequest.hasError)
            {
                m_HasPreviousVolume = false;
                Debug.LogWarning("CoupledFluid baseline GPU readback failed; this sample was skipped.");
                return;
            }

            var partials = m_DiagnosticRequest.GetData<Vector4>();
            double sweVolume = 0.0, particleVolume = 0.0, particleCount = 0.0;
            double rawDivSum = 0.0, rhsSum = 0.0, occupiedCount = 0.0, rhsNonzeroCount = 0.0;
            double projectedDivSum = 0.0, residualSum = 0.0, activeTiles = 0.0;
            double sweSolverDelta = 0.0, sweSpongeDelta = 0.0, sweClampDelta = 0.0;
            double outflowLoss = 0.0, condensedParticle = 0.0, condensationSweGain = 0.0;
            double sublimatedSweLoss = 0.0;
            if (PhysicsDetails) {
                for (int i = 0; i < m_SweGroups; i++)
                {
                    sweVolume += partials[i].x;
                    sweSolverDelta += partials[i].y;
                    sweSpongeDelta += partials[i].z;
                    sweClampDelta += partials[i].w;
                }
                for (int i = m_SweGroups; i < 2 * m_SweGroups; i++)
                {
                    condensationSweGain += partials[i].x;
                    sublimatedSweLoss += partials[i].y;
                }
                int particleStart = 2 * m_SweGroups;
                int gridStart = particleStart + m_ParticleGroups;
                int projectedStart = gridStart + m_GridGroups;
                for (int i = particleStart; i < gridStart; i++)
                {
                    particleVolume += partials[i].x;
                    outflowLoss += partials[i].z;
                    condensedParticle += partials[i].w;
                }
                for (int i = gridStart; i < projectedStart; i++)
                {
                    rawDivSum += partials[i].x;
                    rhsSum += partials[i].y;
                    occupiedCount += partials[i].z;
                    rhsNonzeroCount += partials[i].w;
                }
                for (int i = projectedStart; i < m_ActivityOffset; i++)
                {
                    projectedDivSum += partials[i].x;
                    residualSum += partials[i].y;
                }
            }

            double gridParticles = 0, aboveParticles = 0, belowParticles = 0;
            particleCount = 0;
            for (int i = m_ActivityOffset; i < m_ActivityOffset + m_ParticleGroups; i++) {
                particleCount += partials[i].x;
                gridParticles += partials[i].y;
                aboveParticles += partials[i].z;
                belowParticles += partials[i].w;
            }
            activeTiles = partials[m_ActivityOffset + m_ParticleGroups].x;

            double totalVolume = sweVolume + particleVolume;
            bool shifted = m_PendingWindow.gridShifted;
            string volumeChange = PhysicsDetails && m_HasPreviousVolume && !shifted
            ? CsvNumber(totalVolume - m_PreviousVolume) : "";
            double accountedChange = sweSolverDelta + sweSpongeDelta + sweClampDelta
            - outflowLoss + condensationSweGain - condensedParticle;
            string unexplainedChange = volumeChange.Length > 0
            ? CsvNumber(totalVolume - m_PreviousVolume - accountedChange) : "";
            m_PreviousVolume = totalVolume;
            m_HasPreviousVolume = PhysicsDetails;

            m_DiagnosticsWriter.WriteLine(string.Join(",", new[]
            {
                m_PendingWindow.utc,
                CsvNumber(m_PendingWindow.elapsedSeconds),
                m_PendingWindow.frame.ToString(CultureInfo.InvariantCulture),
                CsvNumber(m_PendingWindow.meanFrameMs),
                CsvNumber(m_PendingWindow.p95FrameMs),
                CsvNumber(m_PendingWindow.maxFrameMs),
                CsvNumber(m_PendingWindow.simulationRate),
                CsvNumber(m_PendingWindow.meanSweSubsteps),
                PhysicsNumber(sweVolume),
                PhysicsNumber(particleVolume),
                PhysicsNumber(totalVolume),
                volumeChange,
                CsvNumber(particleCount),
                PhysicsNumber(occupiedCount),
                PhysicsNumber(occupiedCount > 0.0 ? rawDivSum / occupiedCount : 0.0),
                PhysicsNumber(occupiedCount > 0.0 ? rhsSum / occupiedCount : 0.0),
                PhysicsNumber(rhsNonzeroCount),
                CsvNumber(m_PendingWindow.worldOffset.x),
                CsvNumber(m_PendingWindow.worldOffset.y),
                shifted ? "1" : "0",
                PhysicsNumber(occupiedCount > 0.0 ? projectedDivSum / occupiedCount : 0.0),
                PhysicsNumber(occupiedCount > 0.0 ? residualSum / occupiedCount : 0.0),
                rhsSum > 0.0 ? CsvNumber(residualSum / rhsSum) : "",
                PhysicsNumber(sweSolverDelta),
                PhysicsNumber(sweSpongeDelta),
                PhysicsNumber(sweClampDelta),
                PhysicsNumber(outflowLoss),
                PhysicsNumber(condensedParticle),
                PhysicsNumber(condensationSweGain),
                PhysicsNumber(sublimatedSweLoss),
                PhysicsNumber(accountedChange),
                unexplainedChange,
                "Pcg",
                state.settings.Pressure.Iterations.ToString(CultureInfo.InvariantCulture),
                CsvNumber(m_PendingWindow.measuredSpeed),
                CsvNumber(m_PendingWindow.predictedSpeed),
                CsvNumber(m_PendingWindow.inputMargin),
                CsvNumber(m_PendingWindow.sampleAge),
                CsvNumber(activeTiles),
                CsvNumber(state.apicWork.TileSize.x * state.apicWork.TileSize.y * state.apicWork.TileSize.z),
                PhysicsDetails ? "1" : "0",
                CsvNumber(gridParticles),
                CsvNumber(particleCount - gridParticles),
                CsvNumber(aboveParticles),
                CsvNumber(belowParticles),
                CsvNumber(m_PendingWindow.frames),
                CsvNumber(m_PendingWindow.shiftedFrames),
                CsvNumber(m_PendingWindow.wallSeconds),
                CsvNumber(m_PendingWindow.timings.cpuMs),
                CsvNumber(m_PendingWindow.timings.gpuMs),
                CsvNumber(m_PendingWindow.timings.gpuP95Ms),
                CsvNumber(m_PendingWindow.timings.mainThreadMs),
                CsvNumber(m_PendingWindow.timings.renderThreadMs),
                CsvNumber(m_PendingWindow.timings.presentWaitMs),
                CsvNumber(m_PendingWindow.timings.cpuSamples),
                CsvNumber(m_PendingWindow.timings.gpuSamples),
                CsvNumber(m_PendingWindow.screenWidth),
                CsvNumber(m_PendingWindow.screenHeight),
                m_PendingWindow.focused ? "1" : "0",
                CsvNumber(m_PendingWindow.timeScale),
                CsvNumber(state.settings.Swe.CflNumber),
                CsvNumber(m_PendingWindow.predictedCourant),
                m_PendingWindow.gpuStages.ToCsv(),
                WorkloadCsv(m_DiagnosticRequest.GetData<uint>())
            }));
            m_Recording.Flush();
        }

        // 未取得の時間や、軽量モードで省いた物理量は空欄にする。測定値0と区別する。
        private string PhysicsNumber(double value) => PhysicsDetails ? CsvNumber(value) : "";
        private static string CsvNumber(double value) => double.IsFinite(value)
            ? value.ToString("G17", CultureInfo.InvariantCulture) : "";

        [Serializable]
        private sealed class RunInfo
        {
            public int schemaVersion = 6;
            public string utc, unityVersion, scene, gpu, graphicsApi, cpu, quality;
            public string operatingSystem, applicationVersion, buildGuid;
            public bool editor, developmentBuild, frameTimingEnabled;
            public bool gpuRecorderSupported;
            public string gpuBreakdownStatus;
            public SimulationGpuTimings.StageInfo[] gpuStages = SimulationGpuTimings.Stages;
            public string gpuTimingNotes = "GPU Recorderは3フレーム遅延。返却された窓で集計するため同じ行の粒子数と厳密には同時でない。"
                + "gpu_stage_framesは何らかの区間が取得できた観測フレーム数。各mean_msはその共通分母で平均し、未実行区間は0。"
                + "各samplesはその区間のGPUサンプルが返ったフレーム数で、呼出回数ではない。"
                + "全区間未取得ならmean_msは空欄。開始・ウォームアップ直後4フレームと停止直前の未返却分は含まない。"
                + "非表示実行ではGPU時間が返らない環境があるため、計測中はゲーム画面を表示しておく。"
                + "複数カメラはフレーム内の合計。transparentsには通常の透明物全体を含む。"
                + "parentが空でない区間は親の内訳。親子を重複加算しない。範囲外の描画・GPU待機もあり、合計は全体GPU時間とは一致しない。";
            public string workloadNotes = WorkloadNotes;
            public int systemMemoryMB, graphicsMemoryMB, screenWidth, screenHeight, vSyncCount, targetFrameRate;
            public float renderScale;
            public Vector2Int sweResolution;
            public Vector3Int apicResolution;
            public float sweCellSize, apicCellSize;
            public float apicHeightAboveFraction = 2f / 3f;
            public int fftResolution;
            public float[] fftDomainSizes;
            public OceanSimulationSettings settings;
        }

        private void WriteRunInfo(string path)
        {
            var info = new RunInfo {
                utc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                operatingSystem = SystemInfo.operatingSystem,
                applicationVersion = Application.version, buildGuid = Application.buildGUID,
                unityVersion = Application.unityVersion,
                scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,
                gpu = SystemInfo.graphicsDeviceName, graphicsApi = SystemInfo.graphicsDeviceType.ToString(),
                cpu = SystemInfo.processorType, quality = QualitySettings.names[QualitySettings.GetQualityLevel()],
                editor = Application.isEditor, developmentBuild = Debug.isDebugBuild,
                frameTimingEnabled = FrameTimingManager.IsFeatureEnabled(),
                gpuRecorderSupported = SystemInfo.supportsGpuRecorder,
                gpuBreakdownStatus = state.gpuTimings.Status,
                systemMemoryMB = SystemInfo.systemMemorySize, graphicsMemoryMB = SystemInfo.graphicsMemorySize,
                screenWidth = Screen.width, screenHeight = Screen.height,
                vSyncCount = QualitySettings.vSyncCount, targetFrameRate = Application.targetFrameRate,
                renderScale = UnityEngine.Rendering.Universal.UniversalRenderPipeline.asset != null
                    ? UnityEngine.Rendering.Universal.UniversalRenderPipeline.asset.renderScale : 1,
                sweResolution = state.sweGridRes, apicResolution = state.apicGridRes,
                sweCellSize = state.dxSwe, apicCellSize = state.dxApic,
                settings = state.settings.Copy()
            };
            if (state.fftOcean != null && state.fftOcean.IsReady) {
                info.fftResolution = state.fftOcean.GetDisplacement(0).width;
                info.fftDomainSizes = new float[3];
                for (int i = 0; i < 3; i++) info.fftDomainSizes[i] = state.fftOcean.GetDomainSize(i);
            }
            File.WriteAllText(path, JsonUtility.ToJson(info, true));
        }

        private void CompletePendingReadback()
        {
            if (!m_DiagnosticReadbackPending) return;
            m_DiagnosticRequest.WaitForCompletion();
            WriteCompletedDiagnostics();
        }

        public void StopRecording()
        {
            if (!IsRecording || m_Stopping) return;
            m_Stopping = true;
            var recording = m_Recording;
            try
            {
                // 同期待ちは停止時だけ。間隔に満たない最後の窓も書き出す。
                CompletePendingReadback();
                Capture(true);
                CompletePendingReadback();
            }
            catch (Exception error)
            {
                Debug.LogWarning("CoupledFluid baseline final sample was skipped: " + error.Message);
            }
            finally
            {
                m_DiagnosticEventsActive = false;
                m_FrameTimings?.Dispose();
                m_FrameTimings = null;
                state.gpuTimings.Stop();
                if (state.sweCS != null) state.sweCS.SetInt("_DiagnosticsEnabled", 0);
                if (state.apicCS != null) state.apicCS.SetInt("_DiagnosticsEnabled", 0);
                m_DiagnosticReadbackPending = false;
                m_DiagnosticsWriter?.Dispose();
                m_DiagnosticsWriter = null;
                recording?.Dispose();
                m_Recording = null;
                m_Stopping = false;
                ResetWindow();
            }
            LastRecordingArchive = recording.Complete();
            Debug.Log("計測終了・送付用ZIP: " + LastRecordingArchive);
        }

        public void Dispose()
        {
            try { StopRecording(); }
            catch (Exception error) { Debug.LogWarning("計測ZIPを作成できませんでした。元のCSVとJSONはtempフォルダに残っています: " + error.Message); }
            finally
            {
                DisposeWorkload();
                m_DiagnosticPartials?.Release();
                m_DiagnosticPartials = null;
                m_DiagnosticParticleEvents?.Release();
                m_DiagnosticParticleEvents = null;
                UnityEngine.Object.Destroy(m_DiagnosticsShader);
                m_DiagnosticsShader = null;
            }
        }
    }
}

