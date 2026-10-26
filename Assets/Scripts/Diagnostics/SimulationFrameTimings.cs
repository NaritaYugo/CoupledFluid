using System;
using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;

namespace FluidSimulation
{
    // GPUの完了を待たず、Unityが返したフレーム全体の時間を集計する。
    // ComputeShader.Dispatchの呼び出し時間をGPUの処理時間として扱わない。
    internal sealed class SimulationFrameTimings : IDisposable
    {
        private ProfilerRecorder timingRecorder;
        private readonly FrameTiming[] timings = new FrameTiming[8];
        private readonly Samples cpu = new(), gpu = new(), main = new(), render = new(), present = new();
        private ulong lastTimestamp;

        internal struct Summary
        {
            public double cpuMs, gpuMs, gpuP95Ms, mainThreadMs, renderThreadMs, presentWaitMs;
            public int cpuSamples, gpuSamples;
        }

        private sealed class Samples
        {
            public readonly List<double> values = new();
            private double sum;
            public void Add(double value)
            {
                if (!double.IsFinite(value) || value < 0) return;
                values.Add(value);
                sum += value;
            }
            public double Mean => values.Count > 0 ? sum / values.Count : double.NaN;
            public double P95()
            {
                if (values.Count == 0) return double.NaN;
                values.Sort();
                return values[(int)Math.Ceiling(values.Count * 0.95) - 1];
            }
            public void Clear() { values.Clear(); sum = 0; }
        }

        public SimulationFrameTimings()
        {
            // Unity 6ではRecorderの接続中だけFrameTimingを有効にできる。
            // PlayerSettingsを常時オンにせず、計測終了時に解放する。
            timingRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "GPU Frame Time", 1);
            if (!timingRecorder.Valid) {
                timingRecorder.Dispose();
                timingRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "CPU Main Thread Frame Time", 1);
            }
        }

        public void Capture(bool include)
        {
            // 完了済みの数フレーム前の結果が返る。時間は返却された窓で集計し、
            // 同じ行の粒子数・位置と厳密に同一フレームの値とは扱わない。
            FrameTimingManager.CaptureFrameTimings();
            int count = (int)FrameTimingManager.GetLatestTimings((uint)timings.Length, timings);
            // 最新が先頭。同じ結果が複数回返っても一度だけ数え、古い順に取り込む。
            for (int i = count - 1; i >= 0; i--) {
                FrameTiming timing = timings[i];
                if (timing.frameStartTimestamp <= lastTimestamp) continue;
                lastTimestamp = timing.frameStartTimestamp;
                if (!include) continue;

                if (timing.cpuFrameTime > 0) cpu.Add(timing.cpuFrameTime);
                if (timing.cpuMainThreadFrameTime > 0) main.Add(timing.cpuMainThreadFrameTime);
                if (timing.cpuRenderThreadFrameTime > 0) render.Add(timing.cpuRenderThreadFrameTime);
                if (timing.cpuFrameTime > 0) present.Add(timing.cpuMainThreadPresentWaitTime);
                // GPU時間の0は取得失敗・非対応を表す。0msとして平均を下げない。
                if (timing.gpuFrameTime > 0) gpu.Add(timing.gpuFrameTime);
            }
        }

        public Summary TakeSummary()
        {
            var result = new Summary {
                cpuMs = cpu.Mean, gpuMs = gpu.Mean, gpuP95Ms = gpu.P95(),
                mainThreadMs = main.Mean, renderThreadMs = render.Mean, presentWaitMs = present.Mean,
                cpuSamples = cpu.values.Count, gpuSamples = gpu.values.Count
            };
            cpu.Clear(); gpu.Clear(); main.Clear(); render.Clear(); present.Clear();
            return result;
        }

        public void Dispose() => timingRecorder.Dispose();
    }
}
