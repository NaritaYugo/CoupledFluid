using System;
using System.Text;
using Unity.Collections;
using UnityEngine;

namespace FluidSimulation
{
    internal sealed partial class SimulationDiagnostics
    {
        private const int WorkloadMetricCount = 5;
        private static readonly string[] WorkloadColumns = {
            "dispatch_particles", "grid_particles", "ballistic_particles", "active_tiles", "clear_tiles"
        };
        internal const string WorkloadNotes =
            "workload_framesはウォームアップ後のwindow_framesと同じフレームを対象とする。各平均はフレーム数による単純平均。"
            + "dispatch_particlesは移流前に作った生存粒子一覧の件数で、粒子カーネルに渡す件数。"
            + "grid_particles/ballistic_particlesはP2G直前にその一覧内で生存する粒子を格子内外で分類した件数。"
            + "このフレームに昇華した粒子は次フレームから一覧へ入り、凝縮で消えた粒子は分類に含めない。"
            + "active_tilesはP2G後に作った活動タイル数。clear_tilesはクリアに使った前回のタイル数（初回は全タイル）。"
            + "一時停止フレームは全仕事量を0とする。従来のlive_particles等は区間末尾の状態であり、これらとは採取時点が異なる。"
            + "GPU時間は遅延して届くため、同じ行の仕事量と厳密なフレーム対応はない。集計自身のGPU負荷はdiagnosticsに含む。";

        private ComputeBuffer m_WorkloadPartials, m_WorkloadStats;
        private int m_WorkloadOffset, m_BeginWorkloadKernel, m_CountWorkloadKernel;
        private int m_FinishWorkloadKernel, m_SnapshotWorkloadKernel;
        private bool IncludeWorkload => IsRecording && m_LastIncluded && m_LastFrame == Time.frameCount;

        internal static string WorkloadCsvHeader
        {
            get
            {
                var text = new StringBuilder("workload_frames");
                foreach (string column in WorkloadColumns)
                    text.Append(",workload_").Append(column).Append("_mean,workload_").Append(column).Append("_max");
                return text.ToString();
            }
        }

        private void InitializeWorkload()
        {
            m_WorkloadPartials = new ComputeBuffer((state.settings.Domain.ParticleCapacity + 63) / 64, sizeof(uint) * 2);
            // 各指標は（合計の下位32bit、上位32bit、最大値、フレーム数）。末尾は前回タイル数の一時保存。
            m_WorkloadStats = new ComputeBuffer(WorkloadMetricCount + 1, sizeof(uint) * 4);
            m_BeginWorkloadKernel = RequiredKernel.Find(m_DiagnosticsShader, "BeginWorkload");
            m_CountWorkloadKernel = RequiredKernel.Find(m_DiagnosticsShader, "CountWorkloadParticles");
            m_FinishWorkloadKernel = RequiredKernel.Find(m_DiagnosticsShader, "FinishWorkload");
            m_SnapshotWorkloadKernel = RequiredKernel.Find(m_DiagnosticsShader, "SnapshotWorkload");
            foreach (int kernel in new[] { m_BeginWorkloadKernel, m_FinishWorkloadKernel, m_SnapshotWorkloadKernel })
                m_DiagnosticsShader.SetBuffer(kernel, "_WorkloadStats", m_WorkloadStats);
            foreach (int kernel in new[] { m_BeginWorkloadKernel, m_FinishWorkloadKernel })
                m_DiagnosticsShader.SetBuffer(kernel, "_GridWorkArgsRead", state.apicWork.Arguments);
            foreach (int kernel in new[] { m_CountWorkloadKernel, m_FinishWorkloadKernel })
            {
                m_DiagnosticsShader.SetBuffer(kernel, "_WorkloadPartials", m_WorkloadPartials);
                m_DiagnosticsShader.SetBuffer(kernel, "_WorkloadParticleCount", state.buffers.activeParticleCount);
            }
            m_DiagnosticsShader.SetBuffer(m_CountWorkloadKernel, "_WorkloadParticleList", state.buffers.activeParticleList);
            m_DiagnosticsShader.SetBuffer(m_CountWorkloadKernel, "_Particles", state.buffers.apicParticle);
            m_DiagnosticsShader.SetBuffer(m_SnapshotWorkloadKernel, "_Partials", m_DiagnosticPartials);
            var tiles = state.apicWork.TileSize;
            m_DiagnosticsShader.SetInt("_WorkloadTotalTiles", tiles.x * tiles.y * tiles.z);
        }

        public void BeginWorkload(bool firstClear)
        {
            if (!IncludeWorkload) return;
            using var timing = state.gpuTimings.Measure(SimulationGpuTimings.Stage.Diagnostics);
            m_DiagnosticsShader.SetInt("_WorkloadFirstClear", firstClear ? 1 : 0);
            m_DiagnosticsShader.Dispatch(m_BeginWorkloadKernel, 1, 1, 1);
        }

        public void CountWorkloadParticles()
        {
            if (!IncludeWorkload) return;
            using var timing = state.gpuTimings.Measure(SimulationGpuTimings.Stage.Diagnostics);
            m_DiagnosticsShader.SetVector("_WorldOffset", state.worldOffset);
            m_DiagnosticsShader.DispatchIndirect(m_CountWorkloadKernel, state.buffers.particleDispatchArgs);
        }

        public void FinishWorkload(bool paused = false)
        {
            if (!IncludeWorkload) return;
            using var timing = state.gpuTimings.Measure(SimulationGpuTimings.Stage.Diagnostics);
            m_DiagnosticsShader.SetInt("_WorkloadPaused", paused ? 1 : 0);
            m_DiagnosticsShader.Dispatch(m_FinishWorkloadKernel, 1, 1, 1);
        }

        private void SnapshotWorkload()
        {
            // 同じキュー上でコピー後に合計をリセットする。読み戻し中の次の窓も集計を続けられる。
            m_DiagnosticsShader.SetInt("_WorkloadOutputOffset", m_WorkloadOffset);
            m_DiagnosticsShader.Dispatch(m_SnapshotWorkloadKernel, 1, 1, 1);
        }

        private string WorkloadCsv(NativeArray<uint> data)
        {
            int offset = m_WorkloadOffset * 4;
            uint frames = data[offset + 3];
            var text = new StringBuilder(CsvNumber(frames));
            for (int i = 0; i < WorkloadMetricCount; i++)
            {
                int p = offset + i * 4;
                ulong sum = ((ulong)data[p + 1] << 32) | data[p];
                text.Append(',').Append(frames > 0 ? CsvNumber((double)sum / frames) : "");
                text.Append(',').Append(frames > 0 ? CsvNumber(data[p + 2]) : "");
            }
            return text.ToString();
        }

        private void DisposeWorkload()
        {
            m_WorkloadPartials?.Release(); m_WorkloadPartials = null;
            m_WorkloadStats?.Release(); m_WorkloadStats = null;
        }
    }
}
