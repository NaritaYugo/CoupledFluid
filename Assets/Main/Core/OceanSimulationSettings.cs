using System;
using UnityEngine;

namespace FluidSimulation
{
    // 編集用の設定データ。実行するシミュレーションごとにディープコピーして渡す。
    [Serializable]
    public sealed class OceanSimulationSettings
    {
        public DomainSettings Domain = new();
        public PressureSettings Pressure = new();
        public CouplingSettings Coupling = new();
        public InteractionSettings Interaction = new();
        public SurfaceSettings Surface = new();
        public DiagnosticsSettings Diagnostics = new();

        public OceanSimulationSettings Copy() => JsonUtility.FromJson<OceanSimulationSettings>(JsonUtility.ToJson(this));

        public void Validate()
        {
            if (Domain == null || Pressure == null || Coupling == null || Interaction == null || Surface == null || Diagnostics == null)
                throw new ArgumentException("All simulation setting groups are required.");
            if (Domain.Length.x <= 0 || Domain.Length.y <= 0 || Domain.Length.z <= 0 ||
            Domain.SweCellsPerMeter <= 0 || Domain.ApicCellsPerMeter <= 0 || Domain.ParticleCapacity <= 0 ||
            Surface.CellsPerApicCell <= 0 || Pressure.Iterations < 1)
                throw new ArgumentException("Domain, resolution, capacity and iteration counts must be positive.");
            if (Interaction.Radius <= 0 || Surface.ParticleRadius <= 0 || Surface.IsoLevel <= 0 ||
            Surface.ScreenSpaceBlurRadius <= 0 || !Enum.IsDefined(typeof(SurfaceSettings.RenderMode), Surface.Mode) ||
            Diagnostics.Interval < 0.25f || Diagnostics.Warmup < 0)
                throw new ArgumentException("Invalid interaction, surface or recording settings.");
            RequireFinite(Coupling.FroudeThreshold, Coupling.GradientThreshold, Coupling.LaplacianThreshold,
                Coupling.SublimationRate, Coupling.VerticalVelocityMultiplier, Coupling.SplashVelocityMultiplier,
                Coupling.HorizontalMomentumTransfer, Coupling.VerticalMomentumTransfer, Interaction.Radius,
                Interaction.Force, Surface.SplashSpeedThreshold, Surface.ParticleRadius, Surface.IsoLevel,
                Surface.ScreenSpaceBlurRadius,
                Diagnostics.Interval, Diagnostics.Warmup);
            if (!Enum.IsDefined(typeof(LinearSolverMethod), Pressure.Method) ||
                !float.IsFinite(Pressure.DiagonalShift) || Pressure.DiagonalShift < 1e-5f ||
                !float.IsFinite(Pressure.RelativeTolerance) || Pressure.RelativeTolerance < 0 ||
                !float.IsFinite(Pressure.AbsoluteTolerance) || Pressure.AbsoluteTolerance < 0 ||
                !float.IsFinite(Pressure.JacobiRelaxation) || Pressure.JacobiRelaxation <= 0 || Pressure.JacobiRelaxation > 1)
                throw new ArgumentException("Invalid pressure solver settings.");
            // 最大5枚/ボクセルの三角形を確保する。SWEとAPICは別々に検証して原因を明示する。
            try
            {
                checked
                {
                    long apicX = Domain.Length.x * (long)Domain.ApicCellsPerMeter;
                    long apicY = Domain.Length.y * (long)Domain.ApicCellsPerMeter;
                    long apicZ = Domain.Length.z * (long)Domain.ApicCellsPerMeter;
                    long voxelX = apicX * Surface.CellsPerApicCell;
                    long voxelY = apicY * Surface.CellsPerApicCell;
                    long voxelZ = apicZ * Surface.CellsPerApicCell;
                    if (apicX > int.MaxValue || apicY > int.MaxValue || apicZ > int.MaxValue ||
                        voxelX > int.MaxValue || voxelY > int.MaxValue || voxelZ > int.MaxValue)
                        throw new ArgumentException("APIC/voxel grid dimensions exceed the supported integer range.");

                    long marchingCells = Math.Max(0, voxelX - 1) * Math.Max(0, voxelY - 1) * Math.Max(0, voxelZ - 1);
                    long triangleBytes = marchingCells * 5 * 60;
                    if (Surface.Mode == SurfaceSettings.RenderMode.MarchingCubes && triangleBytes > int.MaxValue)
                        throw new ArgumentException(
                            $"APIC描画用の三角形バッファが {triangleBytes / 1073741824.0:F2} GiB 必要です（ボクセル {voxelX}×{voxelY}×{voxelZ}、単一バッファの上限約2 GiB）。" +
                            " Surface.CellsPerApicCell、Domain.ApicCellsPerMeter、またはDomain.Lengthを下げてください。SWE解像度はこのバッファに影響しません。");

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
        [Tooltip("APICの1mあたりのセル数。描画ボクセル解像度はこの値とCells Per Apic Cellの積になる。")]
        public int ApicCellsPerMeter = 1;
        public int ParticleCapacity = 1000000;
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
        public float LaplacianThreshold = -2.5f;
        public float SublimationRate = 20f;
        public float VerticalVelocityMultiplier = 1f;
        public float SplashVelocityMultiplier = 1f;
        public float HorizontalMomentumTransfer = 0.3f;
        public float VerticalMomentumTransfer = 0.1f;
    }

    [Serializable]
    public sealed class InteractionSettings
    {
        public float Radius = 3f;
        public float Force = 3f;
    }

    [Serializable]
    public sealed class SurfaceSettings
    {
        public enum RenderMode { MarchingCubes, ScreenSpace }

        [Tooltip("APIC水面の描画方法。ScreenSpaceは粒子の深度から画面上で水面を復元する。")]
        public RenderMode Mode = RenderMode.ScreenSpace;
        public float SplashSpeedThreshold = 10f;
        [Tooltip("描画上の粒子半径。SSFRの濃さはAPICMeshマテリアルで別に調整する。")]
        public float ParticleRadius = 0.9f;
        public float IsoLevel = 0.2f;
        [Tooltip("APICセル1辺あたりの描画ボクセル数。APIC解像度を上げるときは、この値を下げると描画用バッファを抑えられる。")]
        public int CellsPerApicCell = 2;
        [Range(0.5f, 3f)] public float ScreenSpaceBlurRadius = 1.5f;
    }

    [Serializable]
    public sealed class DiagnosticsSettings
    {
        public bool Record = false;
        public float Interval = 1f;
        public float Warmup = 3f;
    }
}
