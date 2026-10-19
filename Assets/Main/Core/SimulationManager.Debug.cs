using UnityEngine;
using UnityEngine.InputSystem;

// ゲームビューのデバッグ操作。水の計算と表示の状態は分けて管理する。
public partial class SimulationManager
{
    [SerializeField] private bool enableDebugControls = true;

    private bool showDebugPanel = true;
    private bool showApicWater = true, showOceanWater = true;
    private bool debugPaused, debugPanelMouseHeld;
    private float timeScaleBeforePause = 1f;
    private static readonly Rect DebugPanelRect = new(12, 12, 270, 182);
    private static readonly Rect PauseButtonRect = new(12, 28, 246, 28);
    private static readonly Rect ApicToggleRect = new(12, 62, 246, 26);
    private static readonly Rect OceanToggleRect = new(12, 92, 246, 26);

    private void UpdateDebugControls()
    {
        if (!enableDebugControls)
        {
            ResumeDebugPause();
            return;
        }

        var keyboard = Keyboard.current;
        if (keyboard != null)
        {
            if (keyboard.f1Key.wasPressedThisFrame) showDebugPanel = !showDebugPanel;
            if (keyboard.f2Key.wasPressedThisFrame) ToggleDebugPause();
            if (keyboard.f3Key.wasPressedThisFrame) SetDebugWaterVisibility(!showApicWater, showOceanWater);
            if (keyboard.f4Key.wasPressedThisFrame) SetDebugWaterVisibility(showApicWater, !showOceanWater);
        }

        // Input System専用設定ではIMGUIに入力が届かないため、クリックはここで受け取る。
        var mouse = Mouse.current;
        if (!showDebugPanel || mouse == null || !mouse.leftButton.wasPressedThisFrame) return;
        Vector2 position = GetDebugMousePosition(mouse) - DebugPanelRect.position;
        if (PauseButtonRect.Contains(position)) ToggleDebugPause();
        else if (ApicToggleRect.Contains(position)) SetDebugWaterVisibility(!showApicWater, showOceanWater);
        else if (OceanToggleRect.Contains(position)) SetDebugWaterVisibility(showApicWater, !showOceanWater);
    }

    private void ToggleDebugPause()
    {
        if (debugPaused)
        {
            ResumeDebugPause();
            return;
        }

        timeScaleBeforePause = Time.timeScale;
        Time.timeScale = 0f;
        debugPaused = true;
        mouseInput.Reset();
    }

    private void ResumeDebugPause()
    {
        if (!debugPaused) return;
        Time.timeScale = timeScaleBeforePause;
        debugPaused = false;
        mouseInput.Reset();
    }

    private void SetDebugWaterVisibility(bool apicVisible, bool oceanVisible)
    {
        showApicWater = apicVisible;
        showOceanWater = oceanVisible;
        simulation?.SetWaterVisibility(apicVisible, oceanVisible);
    }

    private bool BlockDebugPanelInteraction()
    {
        var mouse = Mouse.current;
        if (mouse == null || !mouse.leftButton.isPressed)
        {
            debugPanelMouseHeld = false;
            return false;
        }

        // パネルから始まったドラッグは、外へ出てもボタンを離すまで水に渡さない。
        if (enableDebugControls && showDebugPanel && DebugPanelRect.Contains(GetDebugMousePosition(mouse)))
            debugPanelMouseHeld = true;
        return debugPanelMouseHeld;
    }

    private static Vector2 GetDebugMousePosition(Mouse mouse)
    {
        Vector2 position = mouse.position.ReadValue();
        return new Vector2(position.x, Screen.height - position.y);
    }

    private void OnGUI()
    {
        if (!Application.isPlaying || !enableDebugControls || !showDebugPanel || simulation == null) return;

        // IMGUIは描画だけに使用する。入力と水の操作除外には同じ矩形を使う。
        GUI.Box(DebugPanelRect, "水のデバッグ");
        GUI.BeginGroup(DebugPanelRect);
        GUI.Button(PauseButtonRect, debugPaused ? "再開  [F2]" : "一時停止  [F2]");
        GUI.Toggle(ApicToggleRect, showApicWater, "APICの水を表示  [F3]");
        GUI.Toggle(OceanToggleRect, showOceanWater, "SWE・FFTの水を表示  [F4]");
        GUI.Label(new Rect(12, 124, 246, 22), "表示切替中も連成計算は継続します。");
        GUI.Label(new Rect(12, 148, 246, 22), "F1：パネルの表示切替");
        GUI.EndGroup();
    }
}
