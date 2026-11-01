using System;
using UnityEngine;
using FluidSimulation;

[DefaultExecutionOrder(100)]
public class SimulationManager : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void ConfigureFrameRate()
    {
        // VSyncが有効だとモニターのリフレッシュレートが優先されるため、無効にして60 FPSを指定する。
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = 60;
    }

    [Tooltip("共通プリセット。未指定の場合は、このコンポーネントの設定を使う。")]
    [SerializeField] private OceanSimulationProfile profile;
    [SerializeField] private OceanSimulationSettings settings = new();
    [Header("Scene dependencies")]
    [SerializeField] private OceanComputeShaders computeShaders;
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
    private readonly SimulationRecordingControls recordingControls = new();
    private WaterInteraction requestedInteraction;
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
            computeShaders, fftOcean, terrainLayer, trackTarget.position,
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
            recordingControls.Update(simulation);
            if (debugControls.Update(enableDebugControls))
                simulation.SetWaterVisibility(debugControls.ApicVisible, debugControls.OceanVisible);
            WaterInteraction interaction = default;
            if (Time.deltaTime > 0 && !debugControls.BlocksWaterInteraction)
                // 入力速度は実際のフレーム時間で測る。物理側の時間上限で水増ししない。
                interaction = mouseInput.Sample(interactionCamera, Time.unscaledDeltaTime);
            else
                mouseInput.Reset();
            requestedInteraction = interaction;
            simulation.Tick(Time.deltaTime, Time.unscaledDeltaTime, trackTarget.position,
                interaction);
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            enabled = false;
        }
    }

    private void LateUpdate()
    {
        if (simulation == null || !simulation.IsRecording || trackTarget == null) return;
        try
        {
            simulation.RecordDiagnosticsContext(SimulationRecordingControls.Capture(trackTarget, interactionCamera,
                requestedInteraction, debugControls.BlocksWaterInteraction, debugControls.ApicVisible, debugControls.OceanVisible));
        }
        catch (Exception error)
        {
            Debug.LogError("操作記録の書き出しに失敗しました: " + error);
            simulation.StopRecording();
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

    private void OnApplicationQuit()
    {
        try { simulation?.StopRecording(); }
        catch (Exception error) { Debug.LogWarning("計測ZIPを作成できませんでした。tempフォルダに元のCSV・JSONが残っています: " + error.Message); }
    }

    private void OnGUI()
    {
        if (simulation == null) return;
        debugControls.Draw();
        if (debugControls.PanelVisible) recordingControls.Draw(simulation);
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
