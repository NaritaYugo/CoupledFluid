using System;
using UnityEngine;

namespace FluidSimulation
{
    // Authoring data only. Each running simulation receives its own deep copy.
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
            Diagnostics.Interval < 0.25f || Diagnostics.Warmup < 0)
                throw new ArgumentException("Invalid interaction, surface or recording settings.");
            RequireFinite(Coupling.FroudeThreshold, Coupling.GradientThreshold, Coupling.LaplacianThreshold,
                Coupling.SublimationRate, Coupling.VerticalVelocityMultiplier, Coupling.SplashVelocityMultiplier,
                Coupling.HorizontalMomentumTransfer, Coupling.VerticalMomentumTransfer, Interaction.Radius,
                Interaction.Force, Surface.SplashSpeedThreshold, Surface.ParticleRadius, Surface.IsoLevel,
                Diagnostics.Interval, Diagnostics.Warmup);
            if (!Enum.IsDefined(typeof(LinearSolverMethod), Pressure.Method) ||
                !float.IsFinite(Pressure.DiagonalShift) || Pressure.DiagonalShift < 1e-5f ||
                !float.IsFinite(Pressure.RelativeTolerance) || Pressure.RelativeTolerance < 0 ||
                !float.IsFinite(Pressure.AbsoluteTolerance) || Pressure.AbsoluteTolerance < 0 ||
                !float.IsFinite(Pressure.JacobiRelaxation) || Pressure.JacobiRelaxation <= 0 || Pressure.JacobiRelaxation > 1)
                throw new ArgumentException("Invalid pressure solver settings.");
            // ComputeBuffer counts and byte sizes use signed integers in this backend.
            checked
            {
                long x = Domain.Length.x * (long)Domain.ApicCellsPerMeter;
                long y = Domain.Length.y * (long)Domain.ApicCellsPerMeter;
                long z = Domain.Length.z * (long)Domain.ApicCellsPerMeter;
                long voxels = x * y * z * Surface.CellsPerApicCell * Surface.CellsPerApicCell * Surface.CellsPerApicCell;
                if (voxels * 5 * 60 > int.MaxValue || (long)Domain.ParticleCapacity * 80 > int.MaxValue ||
                (long)Domain.Length.x * Domain.Length.z * Domain.SweCellsPerMeter * Domain.SweCellsPerMeter * 16 > int.MaxValue)
                    throw new ArgumentException("Requested GPU buffers exceed this backend's supported size.");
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
        public int SweCellsPerMeter = 2;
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
        public float SplashSpeedThreshold = 10f;
        public float ParticleRadius = 1.5f;
        public float IsoLevel = 0.2f;
        public int CellsPerApicCell = 2;
    }

    [Serializable]
    public sealed class DiagnosticsSettings
    {
        public bool Record = false;
        public float Interval = 1f;
        public float Warmup = 3f;
    }
}
