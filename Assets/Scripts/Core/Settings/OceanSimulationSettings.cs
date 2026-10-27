using System;
using UnityEngine;

namespace FluidSimulation
{
    // 編集用の設定データ。実行するシミュレーションごとにディープコピーして渡す。
    [Serializable]
    public sealed class OceanSimulationSettings
    {
        public DomainSettings Domain = new();
        public SweSettings Swe = new();
        public PressureSettings Pressure = new();
        public CouplingSettings Coupling = new();
        public InteractionSettings Interaction = new();
        public SurfaceSettings Surface = new();
        public DiagnosticsSettings Diagnostics = new();

        public OceanSimulationSettings Copy() => JsonUtility.FromJson<OceanSimulationSettings>(JsonUtility.ToJson(this));

        public void Validate()
        {
            // SWEの時間刻み設定を追加する前のProfile・シーンも従来値で読み込む。
            Swe ??= new SweSettings();
            if (Domain == null || Pressure == null || Coupling == null || Interaction == null || Surface == null || Diagnostics == null)
                throw new ArgumentException("All simulation setting groups are required.");
            if (!float.IsFinite(Swe.CflNumber) || Swe.CflNumber < 0.05f || Swe.CflNumber > 0.5f)
                throw new ArgumentException("SWEのCFL数は0.05〜0.5にしてください。");
            if (Domain.Length.x <= 0 || Domain.Length.y <= 0 || Domain.Length.z <= 0 ||
            Domain.SweCellsPerMeter <= 0 || Domain.ApicCellsPerMeter <= 0 || Domain.ParticleCapacity <= 0 ||
            Pressure.Iterations < 1)
                throw new ArgumentException("Domain, resolution, capacity and iteration counts must be positive.");
            if (Interaction.Radius <= 0 || Surface.ParticleRadius <= 0 ||
            Surface.ScreenSpaceBlurRadius <= 0 ||
            Diagnostics.Interval < 0.25f || Diagnostics.Warmup < 0)
                throw new ArgumentException("Invalid interaction, surface or recording settings.");
            RequireFinite(Coupling.FroudeThreshold, Coupling.GradientThreshold, Coupling.LaplacianThreshold,
                Coupling.SublimationRate, Coupling.TargetParticleVolume,
                Interaction.Radius, Interaction.Force, Surface.ParticleRadius,
                Surface.ScreenSpaceBlurRadius,
                Diagnostics.Interval, Diagnostics.Warmup);
            if (Coupling.TargetParticleVolume < 0.001f)
                throw new ArgumentException("粒子の目標体積は0.001 m³以上にしてください。");
            if (Coupling.MaxSublimationParticlesPerCell < 1)
                throw new ArgumentException("1セル・1更新あたりの昇華粒子数の上限は1以上にしてください。");
            if (!Enum.IsDefined(typeof(LinearSolverMethod), Pressure.Method) ||
                !float.IsFinite(Pressure.DiagonalShift) || Pressure.DiagonalShift < 1e-5f ||
                !float.IsFinite(Pressure.RelativeTolerance) || Pressure.RelativeTolerance < 0 ||
                !float.IsFinite(Pressure.AbsoluteTolerance) || Pressure.AbsoluteTolerance < 0 ||
                !float.IsFinite(Pressure.JacobiRelaxation) || Pressure.JacobiRelaxation <= 0 || Pressure.JacobiRelaxation > 1)
                throw new ArgumentException("Invalid pressure solver settings.");
            // APIC粒子とSWE状態テクスチャの容量を検証する。
            try
            {
                checked
                {
                    long apicX = Domain.Length.x * (long)Domain.ApicCellsPerMeter;
                    long apicY = Domain.Length.y * (long)Domain.ApicCellsPerMeter;
                    long apicZ = Domain.Length.z * (long)Domain.ApicCellsPerMeter;
                    if (apicX > int.MaxValue || apicY > int.MaxValue || apicZ > int.MaxValue)
                        throw new ArgumentException("APIC grid dimensions exceed the supported integer range.");

                    long particleBytes = (long)Domain.ParticleCapacity * 80;
                    if (particleBytes > int.MaxValue)
                        throw new ArgumentException($"APIC粒子バッファが {particleBytes / 1073741824.0:F2} GiB 必要です。Domain.ParticleCapacityを下げてください。");

                    long sweX = Domain.Length.x * (long)Domain.SweCellsPerMeter;
                    long sweY = Domain.Length.z * (long)Domain.SweCellsPerMeter;
                    if (sweX > int.MaxValue || sweY > int.MaxValue || sweX * sweY * 16 > int.MaxValue)
                        throw new ArgumentException($"SWE状態テクスチャが大きすぎます（{sweX}×{sweY}）。Domain.SweCellsPerMeterまたはDomain.Lengthを下げてください。");
                }
            }
            catch (OverflowException error)
            {
                throw new ArgumentException("シミュレーション領域と解像度の積が大きすぎます。解像度またはDomain.Lengthを下げてください。", error);
            }
        }

        private static void RequireFinite(params float[] values)
        {
            foreach (float value in values)
                if (!float.IsFinite(value)) throw new ArgumentException("Settings must be finite numbers.");
        }
    }

    [Serializable]
    public sealed class DomainSettings
    {
        public Vector3Int Length = new(64, 64, 64);
        [Tooltip("SWEの1mあたりのセル数。上げるとSWEテクスチャとサブステップ数が増える。")]
        public int SweCellsPerMeter = 2;
        [Tooltip("APICの1mあたりのセル数。シミュレーション用3Dテクスチャの解像度を決める。")]
        public int ApicCellsPerMeter = 1;
        public int ParticleCapacity = 1000000;
    }

    [Serializable]
    public sealed class SweSettings
    {
        [Tooltip("小さいほど時間刻みを細かくして安定性を優先し、大きいほど更新回数を減らす。0.2は従来値、0.3〜0.4は高速寄り。大きくすると急な衝撃時に荒れやすくなる。再生開始時／Restart時に適用。")]
        [Range(0.05f, 0.5f)] public float CflNumber = 0.2f;
    }

    [Serializable]
    public sealed class PressureSettings
    {
        public LinearSolverMethod Method = LinearSolverMethod.Pcg;
        [Tooltip("PCG only: relative to the initial residual norm.")]
        [Min(0)] public float RelativeTolerance = 1e-5f;
        [Tooltip("PCG only: absolute residual norm threshold.")]
        [Min(0)] public float AbsoluteTolerance = 1e-7f;
        [Tooltip("Jacobi only: 1 means standard Jacobi.")]
        [Range(0.01f,1f)] public float JacobiRelaxation = 1f;
        [Tooltip("Positive diagonal shift prevents singular closed pressure regions; changes A slightly.")]
        [Min(1e-5f)] public float DiagonalShift = 1e-4f;
        [Min(1)] public int Iterations = 8;
    }

    [Serializable]
    public sealed class CouplingSettings
    {
        public float FroudeThreshold = 1f;
        public float GradientThreshold = 1.5f;
        public float LaplacianThreshold = 2.5f;
        [Tooltip("昇華の速さ（1/秒）。大きいほどSWEの水をAPIC粒子へ速く変換する。")]
        public float SublimationRate = 20f;
        [Tooltip("粒子1個あたりの目標体積（m³）。小さいほど生成数が増える。端数は均等に分配し、生成上限で移せない分はSWEに残す。描画半径とは独立。")]
        [Min(0.001f)] public float TargetParticleVolume = 0.02f;
        [Tooltip("SWEの1セル・1更新あたりに生成する粒子数の上限。全セルの合計ではない。上げると生成数と計算負荷が増える。")]
        [Min(1)] public int MaxSublimationParticlesPerCell = 50;
    }

    [Serializable]
    public sealed class InteractionSettings
    {
        public float Radius = 3f;
        [Tooltip("水の速度をマウス速度へ近づける速さ（1/秒）。負の値では逆向きに動かす。")]
        public float Force = 3f;
    }

    [Serializable]
    public sealed class SurfaceSettings
    {
        [Tooltip("描画上の粒子半径。SSFRの濃さはAPICScreenSpaceマテリアルで別に調整する。")]
        public float ParticleRadius = 0.9f;
        [Range(0.5f, 10f)] public float ScreenSpaceBlurRadius = 1.5f;
    }

    [Serializable]
    public sealed class DiagnosticsSettings
    {
        [Tooltip("起動時に自動で計測を始める。オフでもCtrl+Rで開始／停止できる。停止・終了時に送付用ZIPを保存する。")]
        public bool Record = false;
        [Tooltip("質量収支・発散・残差も記録する。高速化の比較ではオフにすると、毎フレームのイベント記録と全格子の集計を省ける。再生開始時に適用。")]
        public bool PhysicsDetails = false;
        public float Interval = 1f;
        public float Warmup = 3f;
    }
}
