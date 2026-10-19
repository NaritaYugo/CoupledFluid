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

        private bool enabled, showPanel = true;
        private bool paused;
        private float timeScaleBeforePause = 1f;
        private static readonly Rect PanelRect = new(12, 12, 270, 182);
        private static readonly Rect PauseButtonRect = new(12, 28, 246, 28);
        private static readonly Rect ApicToggleRect = new(12, 62, 246, 26);
        private static readonly Rect OceanToggleRect = new(12, 92, 246, 26);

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
            if (!enabled || !showPanel) return;
            // IMGUIは描画だけに使用する。入力と水の操作除外には同じ矩形を使う。
            GUI.Box(PanelRect, "水のデバッグ");
            GUI.BeginGroup(PanelRect);
            GUI.Button(PauseButtonRect, paused ? "再開  [F2]" : "一時停止  [F2]");
            GUI.Toggle(ApicToggleRect, ApicVisible, "APICの水を表示  [F3]");
            GUI.Toggle(OceanToggleRect, OceanVisible, "SWE・FFTの水を表示  [F4]");
            GUI.Label(new Rect(12, 124, 246, 22), "表示切替中も連成計算は継続します。");
            GUI.Label(new Rect(12, 148, 246, 22), "F1：パネルの表示切替");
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
