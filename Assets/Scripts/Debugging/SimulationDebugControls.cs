using UnityEngine;
using UnityEngine.InputSystem;

namespace FluidSimulation
{
    // ゲームビューのデバッグ操作。シミュレーションを参照せず、表示の希望と入力の占有を返す。
    internal sealed class SimulationDebugControls
    {
        public bool ApicVisible { get; private set; } = true;
        public bool OceanVisible { get; private set; } = true;
        public bool BlocksWaterInteraction { get; private set; }

        public bool PanelVisible => enabled && showPanel;
        private bool enabled, showPanel = true;
        private bool paused;
        private float timeScaleBeforePause = 1f;
        private static readonly int width = 500;
        private static readonly int lineH = 40;
        private static readonly Rect PanelRect = new(12, 12, width + 12, lineH*9+24);
        private static readonly Rect PauseButtonRect = new(12, lineH + 12, width, lineH);
        private static readonly Rect ApicToggleRect = new(12, lineH * 2 + 12, width, lineH);
        private static readonly Rect OceanToggleRect = new(12, lineH * 3 + 12, width, lineH);

        // 表示の希望が変わったときだけ、呼び出し側に水面の更新を依頼する。
        public bool Update(bool controlsEnabled)
        {
            enabled = controlsEnabled;
            bool previousApic = ApicVisible, previousOcean = OceanVisible;
            if (enabled)
            {
                var keyboard = Keyboard.current;
                if (keyboard != null)
                {
                    if (keyboard.f1Key.wasPressedThisFrame) showPanel = !showPanel;
                    if (keyboard.f2Key.wasPressedThisFrame) TogglePause();
                    if (keyboard.f3Key.wasPressedThisFrame) ApicVisible = !ApicVisible;
                    if (keyboard.f4Key.wasPressedThisFrame) OceanVisible = !OceanVisible;
                }
                HandlePanelClick();
            }
            else Resume();

            UpdateMouseCapture();
            return previousApic != ApicVisible || previousOcean != OceanVisible;
        }

        private void HandlePanelClick()
        {
            // Input System専用設定ではIMGUIに入力が届かないため、クリックはここで受け取る。
            var mouse = Mouse.current;
            if (!showPanel || mouse == null || !mouse.leftButton.wasPressedThisFrame) return;
            Vector2 position = GetMousePosition(mouse) - PanelRect.position;
            if (PauseButtonRect.Contains(position)) TogglePause();
            else if (ApicToggleRect.Contains(position)) ApicVisible = !ApicVisible;
            else if (OceanToggleRect.Contains(position)) OceanVisible = !OceanVisible;
        }

        private void TogglePause()
        {
            if (paused)
            {
                Resume();
                return;
            }
            timeScaleBeforePause = Time.timeScale;
            Time.timeScale = 0f;
            paused = true;
        }

        private void Resume()
        {
            if (!paused) return;
            Time.timeScale = timeScaleBeforePause;
            paused = false;
        }

        private void UpdateMouseCapture()
        {
            var mouse = Mouse.current;
            if (mouse == null || !mouse.leftButton.isPressed)
            {
                BlocksWaterInteraction = false;
                return;
            }

            // パネルから始まったドラッグは、外へ出てもボタンを離すまで水に渡さない。
            if (enabled && showPanel && PanelRect.Contains(GetMousePosition(mouse)))
                BlocksWaterInteraction = true;
        }

        private static Vector2 GetMousePosition(Mouse mouse)
        {
            Vector2 position = mouse.position.ReadValue();
            return new Vector2(position.x, Screen.height - position.y);
        }

        public void Draw()
        {
            if (!PanelVisible) return;

            GUIStyle style = new(GUI.skin.label);
            style.fontSize = 30;

            GUI.Box(PanelRect, "");
            GUI.BeginGroup(PanelRect, style);
            GUI.Label(new Rect(12, 12, width, lineH), "F1：パネルの表示切替", style);
            GUI.Button(PauseButtonRect, paused ? "F2：再開" : "F2：一時停止", style);
            GUI.Toggle(ApicToggleRect, ApicVisible, "F3：APICの水のみ表示", style);
            GUI.Toggle(OceanToggleRect, OceanVisible, "F4：SWE・FFTの水のみ表示", style);
            GUI.Label(new Rect(12, lineH*4+12, width, lineH), "W/A/S/D：移動", style);
            GUI.Label(new Rect(12, lineH*5+12, width, lineH), "Space：ジャンプ", style);
            GUI.Label(new Rect(12, lineH*6+12, width, lineH), "左ドラッグ：インタラクション", style);
            GUI.Label(new Rect(12, lineH*7+12, width, lineH), "右ドラッグ：視点移動", style);
            GUI.Label(new Rect(12, lineH*8+12, width, lineH), "マウスホイール：カメラ距離変更", style);
            GUI.EndGroup();
        }

        // 再生成時も表示の希望は維持し、一時停止と入力の占有だけを解除する。
        public void Reset()
        {
            Resume();
            BlocksWaterInteraction = false;
            enabled = false;
        }
    }
}
