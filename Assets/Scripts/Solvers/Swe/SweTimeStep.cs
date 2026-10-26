using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace FluidSimulation
{
    // 非同期で得た波速から次の刻みを予測する。過去の観測なので厳密なCFL保証ではない。
    internal sealed class SweTimeStep : IDisposable
    {
        // 境界の減衰を従来と同じ強さにするための基準。時間刻みの設定とは独立。
        private const float SpongeReferenceCfl = 0.2f;
        private const float SampleSafetyFactor = 1.5f;
        private const float MaxSampleAgeSeconds = 0.5f;
        private const float Gravity = 9.81f;
        private static readonly float ReferenceSignalSpeed = Mathf.Sqrt(Gravity * 50f) + 15f;
        private static readonly float MinimumWaveSpeed = Mathf.Sqrt(Gravity * SimulationState.MaxInitialWaterDepth);

        private readonly SimulationState state;
        private readonly Queue<InputStep> unobservedInputs = new();
        private AsyncGPUReadbackRequest request;
        private bool pending, hasSample;
        private double simulatedTime, requestTime, sampleTime;
        private float measuredWaveSpeed, fallbackSignalSpeed;

        public float MeasuredSignalSpeed { get; private set; }
        public float PredictedSignalSpeed { get; private set; }
        public float InputSpeedMargin { get; private set; }
        public float SampleAge { get; private set; }

        private readonly struct InputStep
        {
            public readonly double Time;
            public readonly float Speed, Blend;
            public InputStep(double time, float speed, float blend)
            { Time = time; Speed = speed; Blend = blend; }
        }

        public SweTimeStep(SimulationState state)
        {
            this.state = state;
            var shader = state.sweCS;
            shader.SetTexture(state.sweKernels.MeasureSignalSpeed, "_SweSignalSpeedPartials", state.textures.sweSignalSpeedPartials);
            shader.SetTexture(state.sweKernels.ReduceSignalSpeed, "_SweSignalSpeedPartialsRead", state.textures.sweSignalSpeedPartials);
            shader.SetBuffer(state.sweKernels.ReduceSignalSpeed, "_SweSignalSpeed", state.buffers.sweSignalSpeed);
        }

        public int GetSubsteps(float frameDeltaTime, float inputTargetSpeed, float inputBlend)
        {
            if (pending && request.done)
            {
                pending = false;
                if (!request.hasError)
                {
                    Vector2 measured = request.GetData<Vector2>()[0];
                    if (!float.IsFinite(measured.x) || !float.IsFinite(measured.y))
                        throw new InvalidOperationException("SWEの水深・運動量に有限でない値が含まれています。");
                    MeasuredSignalSpeed = measured.x;
                    measuredWaveSpeed = measured.y;
                    sampleTime = requestTime;
                    hasSample = true;
                    // 観測に含まれる入力は捨て、二重に見積もらない。
                    while (unobservedInputs.Count > 0 && unobservedInputs.Peek().Time <= sampleTime)
                        unobservedInputs.Dequeue();
                }
            }

            SampleAge = hasSample ? (float)(simulatedTime - sampleTime) : 0;
            float waveSpeed = Mathf.Max(MinimumWaveSpeed, measuredWaveSpeed);
            float baseSpeed = Mathf.Max(MinimumWaveSpeed, MeasuredSignalSpeed);
            float speed = baseSpeed;
            simulatedTime += frameDeltaTime;
            if (SystemInfo.supportsAsyncGPUReadback)
            {
                if (inputBlend > 0) unobservedInputs.Enqueue(new InputStep(simulatedTime, inputTargetSpeed, inputBlend));
                foreach (var input in unobservedInputs)
                    speed = AfterInput(speed, waveSpeed, input.Speed, input.Blend);
            }
            else
            {
                // 読み戻し非対応時は直前の予測を引き継ぐ。入力履歴は確保しない。
                speed = AfterInput(Mathf.Max(speed, fallbackSignalSpeed), waveSpeed, inputTargetSpeed, inputBlend);
                fallbackSignalSpeed = speed;
            }

            float fallback = !hasSample || SampleAge > MaxSampleAgeSeconds ? ReferenceSignalSpeed : 0;
            // 重力による増速は予測の余裕であり、衝撃まで保証する上限ではない。
            float ageMargin = Gravity * SampleAge;
            float baseBound = Mathf.Max(baseSpeed * SampleSafetyFactor + ageMargin, fallback);
            PredictedSignalSpeed = Mathf.Max(speed * SampleSafetyFactor + ageMargin, fallback);
            InputSpeedMargin = Mathf.Max(0, PredictedSignalSpeed - baseBound);
            return CountSubsteps(frameDeltaTime, state.dxSwe, PredictedSignalSpeed, state.settings.Swe.CflNumber);
        }

        // 操作範囲外の水は元の速度を保ち、範囲内はマウス速度との凸結合になる。
        // そのため入力の上限も加算ではなく同じ補間で更新でき、目標速度以上へ積み上がらない。
        private static float AfterInput(float signalSpeed, float waveSpeed, float targetSpeed, float blend)
            => Mathf.Max(signalSpeed, Mathf.Lerp(signalSpeed, targetSpeed + waveSpeed, blend));

        public static int GetReferenceSubsteps(float frameDeltaTime, float cellSize)
            => CountSubsteps(frameDeltaTime, cellSize, ReferenceSignalSpeed, SpongeReferenceCfl);

        // N = ceil(Δt * a / (CFL * Δx))。セル数ではなくセル幅と特性速度から決める。
        // CFLは無次元。1.5倍の速度予測とg*観測年齢は、非同期観測の遅れを補う別の余裕。
        private static int CountSubsteps(float frameDeltaTime, float cellSize, float speedBound, float cfl)
        {
            float maxDeltaTime = cfl * cellSize / speedBound;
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
            requestTime = simulatedTime;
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
