using System;
using UnityEngine;
using FluidSimulation;

[DefaultExecutionOrder(100)]
public class SimulationManager : MonoBehaviour
{
    [Tooltip("共通プリセット。未指定の場合は、このコンポーネントの設定を使う。")]
    [SerializeField] private OceanSimulationProfile profile;
    [SerializeField] private OceanSimulationSettings settings = new();
    [Header("Scene dependencies")]
    [SerializeField] private ComputeShader sweCS;
    [SerializeField] private ComputeShader apicCS;
    public FftManager fftOcean;
    public Transform trackTarget;
    public LayerMask terrainLayer;
    [SerializeField] private Camera interactionCamera;
    [SerializeField] private OceanGridGenerator oceanGrid;
    [Header("Appearance assets (runtime copies are created)")]
    [SerializeField] private Material apicSurfaceMaterial;
    [SerializeField] private Material fftOceanMaterial;
    [SerializeField] private bool enableDebugControls = true;

    private OceanSimulation simulation;
    private readonly MouseWaterInteraction mouseInput = new();
    private readonly SimulationDebugControls debugControls = new();
    public Vector2 worldOffset => simulation?.WorldOffset ?? Vector2.zero;

    private void OnEnable()
    {
        settings ??= new OceanSimulationSettings();
        try
        {
            if (trackTarget == null || fftOcean == null || oceanGrid == null)
                throw new InvalidOperationException("Assign Track Target, FFT Ocean and Ocean Grid.");
            if (interactionCamera == null) interactionCamera = Camera.main;
            simulation = new OceanSimulation(profile != null ? profile.CreateSnapshot() : settings,
            sweCS, apicCS, fftOcean, terrainLayer, trackTarget.position,
            apicSurfaceMaterial, fftOceanMaterial, oceanGrid);
            simulation.SetWaterVisibility(debugControls.ApicVisible, debugControls.OceanVisible);
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            enabled = false;
        }
    }

    private void Update()
    {
        if (simulation == null || trackTarget == null || fftOcean == null || !fftOcean.IsReady) return;
        try
        {
            if (debugControls.Update(enableDebugControls))
                simulation.SetWaterVisibility(debugControls.ApicVisible, debugControls.OceanVisible);
            float dt = Mathf.Min(Time.deltaTime, 0.0333f);
            WaterInteraction interaction = default;
            if (dt > 0 && !debugControls.BlocksWaterInteraction)
                interaction = mouseInput.Sample(interactionCamera, dt);
            else
                mouseInput.Reset();
            simulation.Tick(Time.deltaTime, Time.unscaledDeltaTime, trackTarget.position,
                interaction);
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            enabled = false;
        }
    }

    private void OnDisable()
    {
        debugControls.Reset();
        simulation?.Dispose();
        simulation = null;
        mouseInput.Reset();
    }

    private void OnValidate() => settings ??= new OceanSimulationSettings();

    private void OnGUI()
    {
        if (simulation != null) debugControls.Draw();
    }

    public void ApplyAppearance()
    {
        simulation?.ApplyAppearance(apicSurfaceMaterial, fftOceanMaterial);
    }

    [ContextMenu("Restart Simulation (apply settings)")]
    public void RestartSimulation()
    {
        if (!Application.isPlaying || !isActiveAndEnabled) return;
        OnDisable();
        OnEnable();
    }
}
