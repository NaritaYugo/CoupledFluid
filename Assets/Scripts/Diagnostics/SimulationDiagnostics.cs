using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace FluidSimulation
{
    internal sealed class SimulationDiagnostics : IDisposable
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
        private bool m_DiagnosticEventsActive;
        private double m_DiagnosticsStartedAt;
        private double m_DiagnosticWallTime, m_DiagnosticSimTime, m_DiagnosticSubsteps;
        private double m_SweMeasuredSpeed, m_SwePredictedSpeed, m_SweInputMargin, m_SweSampleAge;
        private readonly List<float> m_DiagnosticFrameTimes = new();
        private Vector2 m_ObservedWorldOffset;
        private bool m_GridShifted;
        private bool m_HasPreviousVolume;
        private double m_PreviousVolume;
        private DiagnosticWindow m_PendingWindow;

        private struct DiagnosticWindow
        {
            public string utc;
            public double elapsedSeconds;
            public int frame;
            public double meanFrameMs, p95FrameMs, maxFrameMs;
            public double simulationRate, meanSweSubsteps;
            public double measuredSpeed, predictedSpeed, inputMargin, sampleAge;
            public Vector2 worldOffset;
            public bool gridShifted;
        }

        public void Initialize()
        {
            try
            {
                m_DiagnosticsShader = state.settings.Diagnostics.Record
                ? UnityEngine.Object.Instantiate(shaderAsset) : null;
                if (state.settings.Diagnostics.Record && m_DiagnosticsShader == null)
                    Debug.LogError("計測用ComputeShaderが設定されていません。");

                bool recordingAvailable = m_DiagnosticsShader != null;
                // 粒子スロットとSWEセルがそれぞれイベントを記録し、共有のアトミックカウンタを避ける
                // Unityでは記録を無効にした場合も、これらのリソースをバインドする必要がある
                m_DiagnosticParticleEvents = new ComputeBuffer(recordingAvailable ? state.settings.Domain.ParticleCapacity : 1, sizeof(float) * 2);
                state.sweCS.SetTexture(state.sweKernels.UpdateSwe, "_SweDiagnosticEvents", state.textures.sweDiagnosticEvents);
                state.sweCS.SetTexture(state.sweKernels.ApplyCondensation, "_SweDiagnosticEvents", state.textures.sweDiagnosticEvents);
                state.sweCS.SetTexture(state.sweKernels.Sublimate, "_SublimationDiagnosticEvents", state.textures.sublimationDiagnosticEvents);
                state.apicCS.SetBuffer(state.apicKernels.Advect, "_ParticleDiagnosticEvents", m_DiagnosticParticleEvents);
                state.apicCS.SetBuffer(state.apicKernels.Condense, "_ParticleDiagnosticEvents", m_DiagnosticParticleEvents);
                state.sweCS.SetInt("_DiagnosticsEnabled", 0);
                state.apicCS.SetInt("_DiagnosticsEnabled", 0);
                if (!recordingAvailable) return;

                m_SweGroups = (state.sweGridRes.x * state.sweGridRes.y + 255) / 256;
                m_ParticleGroups = (state.settings.Domain.ParticleCapacity + 255) / 256;
                m_GridGroups = (state.apicGridRes.x * state.apicGridRes.y * state.apicGridRes.z + 255) / 256;
                m_DiagnosticPartials = new ComputeBuffer(2 * m_SweGroups + m_ParticleGroups + 2 * m_GridGroups,
                sizeof(float) * 4);

                m_SweKernel = RequiredKernel.Find(m_DiagnosticsShader, "SumSwe");
                m_ParticleKernel = RequiredKernel.Find(m_DiagnosticsShader, "SumParticles");
                m_GridKernel = RequiredKernel.Find(m_DiagnosticsShader, "SumApicGrid");
                m_ClearEventsKernel = RequiredKernel.Find(m_DiagnosticsShader, "ClearEvents");
                m_ProjectSumKernel = RequiredKernel.Find(m_DiagnosticsShader, "SumProjectedGrid");
                m_DiagnosticsShader.SetBuffer(m_ProjectSumKernel, "_GridWorkArgsRead", state.apicWork.Arguments);
                m_DiagnosticsShader.SetInts("_SweSize", state.sweGridRes.x, state.sweGridRes.y);
                // APICの計算グリッドは x、水平z、鉛直y の順に並ぶ
                m_DiagnosticsShader.SetInts("_ApicSize", state.apicGridRes.x, state.apicGridRes.z, state.apicGridRes.y);
                m_DiagnosticsShader.SetInt("_ParticleCapacity", state.settings.Domain.ParticleCapacity);
                m_DiagnosticsShader.SetInt("_SweGroupCount", m_SweGroups);
                m_DiagnosticsShader.SetFloat("_SweCellSize", state.dxSwe);
                m_DiagnosticsShader.SetFloat("_ApicCellSize", state.dxApic);

                string directory = Path.Combine(Application.persistentDataPath, "REIMU");
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory,
                "baseline-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".csv");
                m_DiagnosticsWriter = new StreamWriter(path, false) { AutoFlush = true };
                m_DiagnosticsWriter.WriteLine("utc,elapsed_s,frame,frame_mean_ms,frame_p95_ms,frame_max_ms,simulation_rate,swe_substeps_mean,swe_volume_m3,particle_volume_m3,total_volume_m3,volume_change_m3,live_particles,occupied_apic_cells,raw_grid_div_abs_mean_per_s,pressure_rhs_abs_mean,rhs_nonzero_cells,world_offset_x,world_offset_z,grid_shifted,projected_grid_div_abs_mean_per_s,pressure_residual_abs_mean,pressure_residual_to_rhs_ratio,swe_solver_delta_m3,swe_sponge_delta_m3,swe_clamp_delta_m3,particle_outflow_loss_m3,condensed_particle_m3,condensation_swe_gain_m3,sublimated_swe_loss_m3,accounted_volume_change_m3,unexplained_volume_change_m3,pressure_solver,pressure_iterations,swe_measured_speed_mean_m_s,swe_predicted_speed_mean_m_s,swe_input_margin_mean_m_s,swe_sample_age_mean_s,active_apic_tiles,total_apic_tiles");
                m_DiagnosticsStartedAt = Time.realtimeSinceStartupAsDouble;
                m_ObservedWorldOffset = state.worldOffset;
                Debug.Log("REIMU baseline recording: " + path);
            }
            catch (Exception error)
            {
                Debug.LogError("REIMU baseline recording could not start: " + error.Message);
                Dispose();
                throw;
            }
        }

        public void RecordFrame(float wallSeconds, float simulatedSeconds, int sweSubsteps, SweTimeStep timeStep)
        {
            if (m_DiagnosticsWriter == null ||
            Time.realtimeSinceStartupAsDouble - m_DiagnosticsStartedAt < state.settings.Diagnostics.Warmup)
                return;

            if (wallSeconds <= 0.0f) return;

            if (!m_DiagnosticEventsActive)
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
                    Debug.LogError("REIMU baseline counters could not start: " + error.Message);
                    Dispose();
                    throw;
                }
            }

            m_DiagnosticWallTime += wallSeconds;
            m_DiagnosticSimTime += simulatedSeconds;
            m_DiagnosticSubsteps += sweSubsteps;
            m_SweMeasuredSpeed += timeStep.MeasuredSignalSpeed;
            m_SwePredictedSpeed += timeStep.PredictedSignalSpeed;
            m_SweInputMargin += timeStep.InputSpeedMargin;
            m_SweSampleAge += timeStep.SampleAge;
            m_DiagnosticFrameTimes.Add(wallSeconds * 1000.0f);
        }

        public void Capture()
        {
            if (m_DiagnosticsWriter == null) return;

            if (state.worldOffset != m_ObservedWorldOffset)
            {
                m_GridShifted = true;
                m_ObservedWorldOffset = state.worldOffset;
            }

            if (m_DiagnosticReadbackPending)
            {
                if (!m_DiagnosticRequest.done) return;
                try
                {
                    WriteCompletedDiagnostics();
                }
                catch (Exception error)
                {
                    Debug.LogError("REIMU baseline readback failed: " + error.Message);
                    Dispose();
                    throw;
                }
            }

            if (m_DiagnosticWallTime < state.settings.Diagnostics.Interval || m_DiagnosticFrameTimes.Count == 0)
                return;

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
                    measuredSpeed = m_SweMeasuredSpeed / frames.Length,
                    predictedSpeed = m_SwePredictedSpeed / frames.Length,
                    inputMargin = m_SweInputMargin / frames.Length,
                    sampleAge = m_SweSampleAge / frames.Length,
                    worldOffset = state.worldOffset,
                    gridShifted = m_GridShifted
                };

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
                m_DiagnosticsShader.SetTexture(m_GridKernel, "_RawDivergence", state.textures.rawDivergence);
                m_DiagnosticsShader.SetTexture(m_GridKernel, "_PressureRhs", state.textures.divergence);
                m_DiagnosticsShader.SetBuffer(m_GridKernel, "_Partials", m_DiagnosticPartials);
                m_DiagnosticsShader.Dispatch(m_GridKernel, m_GridGroups, 1, 1);

                m_DiagnosticsShader.SetInt("_OutputOffset", 2 * m_SweGroups + m_ParticleGroups + m_GridGroups);
                m_DiagnosticsShader.SetTexture(m_ProjectSumKernel, "_GridMass", state.textures.cellMass);
                m_DiagnosticsShader.SetTexture(m_ProjectSumKernel, "_ProjectedFaceX", state.textures.xVelocity);
                m_DiagnosticsShader.SetTexture(m_ProjectSumKernel, "_ProjectedFaceY", state.textures.yVelocity);
                m_DiagnosticsShader.SetTexture(m_ProjectSumKernel, "_ProjectedFaceZ", state.textures.zVelocity);
                m_DiagnosticsShader.SetTexture(m_ProjectSumKernel, "_LinearResidual", state.pressureResidual);
                m_DiagnosticsShader.SetBuffer(m_ProjectSumKernel, "_Partials", m_DiagnosticPartials);
                m_DiagnosticsShader.Dispatch(m_ProjectSumKernel, m_GridGroups, 1, 1);

                m_DiagnosticRequest = AsyncGPUReadback.Request(m_DiagnosticPartials);
                m_DiagnosticReadbackPending = true;
                m_DiagnosticWallTime = m_DiagnosticSimTime = m_DiagnosticSubsteps = 0.0;
                m_SweMeasuredSpeed = m_SwePredictedSpeed = m_SweInputMargin = m_SweSampleAge = 0;
                m_DiagnosticFrameTimes.Clear();
                m_GridShifted = false;
            }
            catch (Exception error)
            {
                Debug.LogError("REIMU baseline sample failed: " + error.Message);
                Dispose();
                throw;
            }
        }

        private void WriteCompletedDiagnostics()
        {
            m_DiagnosticReadbackPending = false;
            if (m_DiagnosticRequest.hasError)
            {
                m_HasPreviousVolume = false;
                Debug.LogWarning("REIMU baseline GPU readback failed; this sample was skipped.");
                return;
            }

            var partials = m_DiagnosticRequest.GetData<Vector4>();
            double sweVolume = 0.0, particleVolume = 0.0, particleCount = 0.0;
            double rawDivSum = 0.0, rhsSum = 0.0, occupiedCount = 0.0, rhsNonzeroCount = 0.0;
            double projectedDivSum = 0.0, residualSum = 0.0, activeTiles = 0.0;
            double sweSolverDelta = 0.0, sweSpongeDelta = 0.0, sweClampDelta = 0.0;
            double outflowLoss = 0.0, condensedParticle = 0.0, condensationSweGain = 0.0;
            double sublimatedSweLoss = 0.0;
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
                particleCount += partials[i].y;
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
            for (int i = projectedStart; i < partials.Length; i++)
            {
                projectedDivSum += partials[i].x;
                residualSum += partials[i].y;
                activeTiles += partials[i].w;
            }

            double totalVolume = sweVolume + particleVolume;
            bool shifted = m_PendingWindow.gridShifted;
            string volumeChange = m_HasPreviousVolume && !shifted
            ? CsvNumber(totalVolume - m_PreviousVolume) : "";
            double accountedChange = sweSolverDelta + sweSpongeDelta + sweClampDelta
            - outflowLoss + condensationSweGain - condensedParticle;
            string unexplainedChange = volumeChange.Length > 0
            ? CsvNumber(totalVolume - m_PreviousVolume - accountedChange) : "";
            m_PreviousVolume = totalVolume;
            m_HasPreviousVolume = true;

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
                CsvNumber(sweVolume),
                CsvNumber(particleVolume),
                CsvNumber(totalVolume),
                volumeChange,
                CsvNumber(particleCount),
                CsvNumber(occupiedCount),
                CsvNumber(occupiedCount > 0.0 ? rawDivSum / occupiedCount : 0.0),
                CsvNumber(occupiedCount > 0.0 ? rhsSum / occupiedCount : 0.0),
                CsvNumber(rhsNonzeroCount),
                CsvNumber(m_PendingWindow.worldOffset.x),
                CsvNumber(m_PendingWindow.worldOffset.y),
                shifted ? "1" : "0",
                CsvNumber(occupiedCount > 0.0 ? projectedDivSum / occupiedCount : 0.0),
                CsvNumber(occupiedCount > 0.0 ? residualSum / occupiedCount : 0.0),
                rhsSum > 0.0 ? CsvNumber(residualSum / rhsSum) : "",
                CsvNumber(sweSolverDelta),
                CsvNumber(sweSpongeDelta),
                CsvNumber(sweClampDelta),
                CsvNumber(outflowLoss),
                CsvNumber(condensedParticle),
                CsvNumber(condensationSweGain),
                CsvNumber(sublimatedSweLoss),
                CsvNumber(accountedChange),
                unexplainedChange,
                state.settings.Pressure.Method.ToString(),
                state.settings.Pressure.Iterations.ToString(CultureInfo.InvariantCulture),
                CsvNumber(m_PendingWindow.measuredSpeed),
                CsvNumber(m_PendingWindow.predictedSpeed),
                CsvNumber(m_PendingWindow.inputMargin),
                CsvNumber(m_PendingWindow.sampleAge),
                CsvNumber(activeTiles),
                CsvNumber(state.apicWork.TileSize.x * state.apicWork.TileSize.y * state.apicWork.TileSize.z)
            }));
        }

        private static string CsvNumber(double value) => value.ToString("G17", CultureInfo.InvariantCulture);

        public void Dispose()
        {
            try
            {
                if (m_DiagnosticReadbackPending)
                {
                    m_DiagnosticRequest.WaitForCompletion();
                    if (m_DiagnosticsWriter != null) WriteCompletedDiagnostics();
                }
            }
            catch (Exception error)
            {
                Debug.LogWarning("REIMU baseline final sample was skipped: " + error.Message);
            }
            finally
            {
                m_DiagnosticEventsActive = false;
                if (state.sweCS != null) state.sweCS.SetInt("_DiagnosticsEnabled", 0);
                if (state.apicCS != null) state.apicCS.SetInt("_DiagnosticsEnabled", 0);
                m_DiagnosticReadbackPending = false;
                m_DiagnosticsWriter?.Dispose();
                m_DiagnosticsWriter = null;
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

