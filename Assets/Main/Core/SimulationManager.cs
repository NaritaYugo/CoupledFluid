using System;
using UnityEngine;
using FluidSimulation;

[DefaultExecutionOrder(100)]
public partial class SimulationManager : MonoBehaviour
{
    [Tooltip("Optional reusable preset. When empty, the scene's local settings are used.")]
    [SerializeField] private OceanSimulationProfile profile;
    [SerializeField] private OceanSimulationSettings settings;
    [Header("Scene dependencies")]
    [SerializeField] private ComputeShader sweCS;
    [SerializeField] private ComputeShader apicCS;
    [SerializeField] private ComputeShader voxelizerCS;
    public FFTManager fftOcean;
    public Transform trackTarget;
    public LayerMask terrainLayer;
    [SerializeField] private Camera interactionCamera;
    [SerializeField] private OceanGridGenerator oceanGrid;
    [Header("Appearance assets (runtime copies are created)")]
    [SerializeField] private Material fluidMeshMaterial;
    [SerializeField] private Material splashMaterial;
    [SerializeField] private Material fftOceanMaterial;

    private OceanSimulation simulation;
    private readonly MouseWaterInteraction mouseInput = new();
    public Vector2 worldOffset => simulation?.WorldOffset ?? Vector2.zero;

    private void OnEnable()
    {
        EnsureSettings();
        try
        {
            if (trackTarget == null || fftOcean == null || oceanGrid == null)
                throw new InvalidOperationException("Assign Track Target, FFT Ocean and Ocean Grid.");
            if (interactionCamera == null) interactionCamera = Camera.main;
            simulation = new OceanSimulation(profile != null ? profile.CreateSnapshot() : settings,
            sweCS, apicCS, voxelizerCS, fftOcean, terrainLayer, trackTarget.position,
            fluidMeshMaterial, splashMaterial, fftOceanMaterial, oceanGrid);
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
            float dt = Mathf.Min(Time.deltaTime, 0.0333f);
            simulation.Tick(Time.deltaTime, Time.unscaledDeltaTime, trackTarget.position,
            mouseInput.Sample(interactionCamera, dt));
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            enabled = false;
        }
    }

    private void OnDisable()
    {
        simulation?.Dispose();
        simulation = null;
        mouseInput.Reset();
    }

    private void OnValidate() => EnsureSettings();

    public void ApplyAppearance()
    {
        simulation?.ApplyAppearance(fluidMeshMaterial, splashMaterial, fftOceanMaterial);
    }

    [ContextMenu("Restart Simulation (apply settings)")]
    public void RestartSimulation()
    {
        if (!Application.isPlaying || !isActiveAndEnabled) return;
        OnDisable();
        OnEnable();
    }
}
