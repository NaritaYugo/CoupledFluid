using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace FluidSimulation
{
    // 最大波速を非同期で読み、次のフレームの更新回数を見積もる。
    // 同期待ちは行わないため、未取得・古い結果には従来の見積もりを使う。
    // 過去の観測からの予測なので、突発的な変化に対する厳密なCFL保証ではない。
    internal sealed class SweTimeStep : IDisposable
    {
        private const float Cfl = 0.2f;
        private const float SampleSafetyFactor = 1.5f;
        private const int MaxSampleAgeFrames = 3;

        // 既存の昇華量と境界減衰の換算にも使う基準。通常時のSWE刻みには固定しない。
        private static readonly float ReferenceSignalSpeed = Mathf.Sqrt(9.81f * 50f) + 15f;
        private static readonly float MinimumSignalSpeed = Mathf.Sqrt(9.81f * SimulationState.MaxInitialWaterDepth) + 15f;

        private readonly SimulationState state;
        private AsyncGPUReadbackRequest request;
        private bool pending, hasSample;
        private int requestFrame, sampleFrame;
        private float measuredSignalSpeed;

        public SweTimeStep(SimulationState state)
        {
            this.state = state;
            var shader = state.sweCS;
            shader.SetTexture(state.sweKernels.MeasureSignalSpeed, "_SweSignalSpeedPartials", state.textures.sweSignalSpeedPartials);
            shader.SetTexture(state.sweKernels.ReduceSignalSpeed, "_SweSignalSpeedPartialsRead", state.textures.sweSignalSpeedPartials);
            shader.SetBuffer(state.sweKernels.ReduceSignalSpeed, "_SweSignalSpeed", state.buffers.sweSignalSpeed);
        }

        public int GetSubsteps(float frameDeltaTime, float inputVelocityIncrease)
        {
            if (pending && request.done)
            {
                pending = false;
                hasSample = !request.hasError;
                if (hasSample)
                {
                    measuredSignalSpeed = request.GetData<float>()[0];
                    sampleFrame = requestFrame;
                    if (!float.IsFinite(measuredSignalSpeed))
                        throw new InvalidOperationException("SWEの水深・運動量に有限でない値が含まれています。");
                }
            }

            // 観測は過去の状態なので余裕を持たせる。マウスで今から加える速度も先に考慮する。
            float speedBound = Mathf.Max(MinimumSignalSpeed, measuredSignalSpeed * SampleSafetyFactor);
            if (!hasSample || Time.frameCount - sampleFrame > MaxSampleAgeFrames)
                speedBound = Mathf.Max(speedBound, ReferenceSignalSpeed);
            speedBound += Mathf.Max(0, inputVelocityIncrease) * SampleSafetyFactor;
            return CountSubsteps(frameDeltaTime, state.dxSwe, speedBound);
        }

        public static int GetReferenceSubsteps(float frameDeltaTime, float cellSize)
            => CountSubsteps(frameDeltaTime, cellSize, ReferenceSignalSpeed);

        private static int CountSubsteps(float frameDeltaTime, float cellSize, float speedBound)
        {
            float maxDeltaTime = Cfl * cellSize / speedBound;
            if (!float.IsFinite(maxDeltaTime) || maxDeltaTime <= 0 || frameDeltaTime / maxDeltaTime >= int.MaxValue)
                throw new InvalidOperationException("SWEの波速が大きすぎて時間刻みを計算できません。");
            return Mathf.Max(1, Mathf.CeilToInt(frameDeltaTime / maxDeltaTime));
        }

        public void Measure(Vector2Int groups)
        {
            if (pending || !SystemInfo.supportsAsyncGPUReadback) return;
            var shader = state.sweCS;
            shader.SetTexture(state.sweKernels.MeasureSignalSpeed, "_SweStateRead", state.textures.sweStateRead);
            shader.Dispatch(state.sweKernels.MeasureSignalSpeed, groups.x, groups.y, 1);
            shader.Dispatch(state.sweKernels.ReduceSignalSpeed, 1, 1, 1);
            request = AsyncGPUReadback.Request(state.buffers.sweSignalSpeed);
            requestFrame = Time.frameCount;
            pending = true;
        }

        public void Dispose()
        {
            // 通常のフレームでは待たず、バッファを破棄するときだけ完了を待つ。
            if (pending) request.WaitForCompletion();
            pending = false;
        }
    }
}
