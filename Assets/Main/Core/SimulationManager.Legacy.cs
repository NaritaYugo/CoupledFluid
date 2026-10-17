using UnityEngine;
using FluidSimulation;

// Serialized migration only. Do not use these fields in simulation code.
public partial class SimulationManager
{
    [SerializeField, HideInInspector] private int settingsVersion;
    [SerializeField, HideInInspector] private Vector3Int m_DomainLength = new(64, 64, 64);
    [SerializeField, HideInInspector] private int m_SweCellsPerMeter = 2;
    [SerializeField, HideInInspector] private int m_ApicCellsPerMeter = 1;
    [SerializeField, HideInInspector] private int m_MaxParticles = 1000000;
    [SerializeField, HideInInspector] private int m_PcgIterations = 8;
    [SerializeField, HideInInspector] private float m_ToApicFroudeTH = 1f;
    [SerializeField, HideInInspector] private float m_ToApicGradTH = 1.5f;
    [SerializeField, HideInInspector] private float m_ToApicLaplacianTH = -2.5f;
    [SerializeField, HideInInspector] private float m_SublimatePerSecond = 20f;
    [SerializeField, HideInInspector] private float m_SublimateVerticalMulti = 1f;
    [SerializeField, HideInInspector] private float m_SublimateSplashMulti = 1f;
    [SerializeField, HideInInspector] private float m_ToSweHorizontalTransfer = 0.3f;
    [SerializeField, HideInInspector] private float m_ToSweVerticalMomTransfer = 0.1f;
    [SerializeField, HideInInspector] private float mouseRadius = 3f;
    [SerializeField, HideInInspector] private float mouseForce = 3f;
    [SerializeField, HideInInspector] private float m_SplashStretchTH = 10f;
    [SerializeField, HideInInspector] private float m_McParticleRadius = 1.5f;
    [SerializeField, HideInInspector] private float m_IsoLevelTH = 0.2f;
    [SerializeField, HideInInspector] private int m_McCellsPerApicCell = 2;
    [SerializeField, HideInInspector] private bool m_RecordDiagnostics = false;
    [SerializeField, HideInInspector] private float m_DiagnosticsInterval = 1f;
    [SerializeField, HideInInspector] private float m_DiagnosticsWarmup = 3f;
    private void EnsureSettings()
    {
        if (settingsVersion >= 1 && settings != null) return;
        settings = new OceanSimulationSettings();
        settings.Domain.Length = m_DomainLength;
        settings.Domain.SweCellsPerMeter = m_SweCellsPerMeter;
        settings.Domain.ApicCellsPerMeter = m_ApicCellsPerMeter;
        settings.Domain.ParticleCapacity = m_MaxParticles;
        settings.Pressure.Iterations = m_PcgIterations;
        settings.Coupling.FroudeThreshold = m_ToApicFroudeTH;
        settings.Coupling.GradientThreshold = m_ToApicGradTH;
        settings.Coupling.LaplacianThreshold = m_ToApicLaplacianTH;
        settings.Coupling.SublimationRate = m_SublimatePerSecond;
        settings.Coupling.VerticalVelocityMultiplier = m_SublimateVerticalMulti;
        settings.Coupling.SplashVelocityMultiplier = m_SublimateSplashMulti;
        settings.Coupling.HorizontalMomentumTransfer = m_ToSweHorizontalTransfer;
        settings.Coupling.VerticalMomentumTransfer = m_ToSweVerticalMomTransfer;
        settings.Interaction.Radius = mouseRadius;
        settings.Interaction.Force = mouseForce;
        settings.Surface.SplashSpeedThreshold = m_SplashStretchTH;
        settings.Surface.ParticleRadius = m_McParticleRadius;
        settings.Surface.IsoLevel = m_IsoLevelTH;
        settings.Surface.CellsPerApicCell = m_McCellsPerApicCell;
        settings.Diagnostics.Record = m_RecordDiagnostics;
        settings.Diagnostics.Interval = m_DiagnosticsInterval;
        settings.Diagnostics.Warmup = m_DiagnosticsWarmup;
        settingsVersion = 1;
    }
}

