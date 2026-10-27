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
        private readonly FrameTiming[] timings = new FrameTiming[64];
        private readonly Samples cpu = new(), gpu = new(), main = new(), render = new(), present = new();
        private ulong lastCpuTimestamp, lastGpuTimestamp;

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
            // Recorderは計測中だけ接続する。FrameTimingManager APIを通常ビルドでも
            // 確実に使えるよう、PlayerSettingsのFrame Timing Statsも有効にしている。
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
                AddTiming(timings[i], include);
            }
        }

        private void AddTiming(FrameTiming timing, bool include)
        {
            ulong timestamp = timing.frameStartTimestamp;
            if (!include)
            {
                // ウォームアップ中のフレームは、GPU結果が後から届いても集計しない。
                lastCpuTimestamp = Math.Max(lastCpuTimestamp, timestamp);
                lastGpuTimestamp = Math.Max(lastGpuTimestamp, timestamp);
                return;
            }
            if (timestamp > lastCpuTimestamp && timing.cpuFrameTime > 0)
            {
                lastCpuTimestamp = timestamp;
                if (timing.cpuFrameTime > 0) cpu.Add(timing.cpuFrameTime);
                if (timing.cpuMainThreadFrameTime > 0) main.Add(timing.cpuMainThreadFrameTime);
                if (timing.cpuRenderThreadFrameTime > 0) render.Add(timing.cpuRenderThreadFrameTime);
                if (timing.cpuFrameTime > 0) present.Add(timing.cpuMainThreadPresentWaitTime);
            }
            // CPUだけが先に返ったフレームも、GPU時間が取得できた時点で一度だけ数える。
            // GPU時間の0は未取得・非対応を表し、取得済みの印も付けない。
            if (timestamp > lastGpuTimestamp && timing.gpuFrameTime > 0)
            {
                lastGpuTimestamp = timestamp;
                gpu.Add(timing.gpuFrameTime);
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
