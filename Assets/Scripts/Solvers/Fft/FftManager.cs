using System;
using UnityEngine;
using FluidSimulation;

[DefaultExecutionOrder(-100)]
public class FftManager : MonoBehaviour, IOceanWaveField
{
    [SerializeField] private FftOceanSettings settings;
    [SerializeField] private OceanComputeShaders computeShaders;
    private FftOceanSimulation simulation;
    public bool IsReady => simulation != null && simulation.IsReady;
    public Texture GetDisplacement(int cascade) => simulation.GetDisplacement(cascade);
    public float GetDomainSize(int cascade) => simulation.GetDomainSize(cascade);

    private void OnEnable()
    {
        EnsureSettings();
        try
        {
            if (computeShaders == null) throw new InvalidOperationException("Compute Shadersを設定してください。");
            simulation = new FftOceanSimulation(settings, computeShaders.Fft);
        }
        catch (Exception error) { Debug.LogException(error, this); enabled = false; }
    }
    private void Update()
    {
        if (Time.deltaTime <= 0) return;
        try
        {
            using (SimulationGpuTimings.MeasureFft(this)) simulation?.Tick(Time.time);
        }
        catch (Exception error) { Debug.LogException(error, this); enabled = false; }
    }
    private void OnDisable() { simulation?.Dispose(); simulation = null; }
    private void OnValidate() => EnsureSettings();
    [ContextMenu("Restart FFT (apply settings)")]
    public void RestartSimulation()
    {
        if (!Application.isPlaying || !isActiveAndEnabled) return;
        OnDisable(); OnEnable();
    }

    // 非表示のフィールドは、設定を分類する前に作成したシーンのデータを引き継ぐために残す
    [SerializeField, HideInInspector] private int settingsVersion;
    [SerializeField, HideInInspector] private int resolution = 256;
    [SerializeField, HideInInspector] private int lodCount = 3;
    [SerializeField, HideInInspector] private float[] domainSizes = new float[] { 20f, 80f, 320f };
    [SerializeField, HideInInspector] private float windSpeed = 12f;
    [SerializeField, HideInInspector] private float windDirection = 0f;
    [SerializeField, HideInInspector] private float fetch = 100000f;
    [SerializeField, HideInInspector] private float peakEnhancement = 3.3f;
    [SerializeField, HideInInspector] private float spreadStrength = 2f;
    [SerializeField, HideInInspector] private float[] lodAmplitudes = new float[] { 0.5f, 1f, 1f };
    private void EnsureSettings()
    {
        if (settingsVersion >= 1 && settings != null) return;
        settings = new FftOceanSettings();
        settings.resolution = resolution;
        settings.lodCount = lodCount;
        settings.domainSizes = domainSizes;
        settings.windSpeed = windSpeed;
        settings.windDirection = windDirection;
        settings.fetch = fetch;
        settings.peakEnhancement = peakEnhancement;
        settings.spreadStrength = spreadStrength;
        settings.lodAmplitudes = lodAmplitudes;
        settingsVersion = 1;
    }
}
