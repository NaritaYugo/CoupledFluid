using System;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

namespace FluidSimulation
{
    // 通常ビルドでも利用する。デバッグ用の水面表示パネルとは独立した操作。
    internal sealed class SimulationRecordingControls
    {
        private string error;

        public void Update(OceanSimulation simulation)
        {
            var keyboard = Keyboard.current;
            if (keyboard == null || !Application.isFocused ||
                !(keyboard.leftCtrlKey.isPressed || keyboard.rightCtrlKey.isPressed)) return;
            try
            {
                if (keyboard.rKey.wasPressedThisFrame)
                {
                    error = null;
                    if (simulation.IsRecording) simulation.StopRecording();
                    else simulation.StartRecording();
                }
                if (keyboard.oKey.wasPressedThisFrame)
                {
                    string directory = Path.Combine(Application.persistentDataPath, "REIMU");
                    Directory.CreateDirectory(directory);
                    Application.OpenURL(new Uri(directory + Path.DirectorySeparatorChar).AbsoluteUri);
                }
            }
            catch (Exception exception)
            {
                error = exception.Message;
                Debug.LogError("計測ファイルの操作に失敗しました: " + exception);
            }
        }

        public static SimulationRecordingContext Capture(Transform target, Camera camera,
            WaterInteraction requested, bool blocked, bool apicVisible, bool oceanVisible)
        {
            var keyboard = Keyboard.current;
            var mouse = Mouse.current;
            var gamepad = Gamepad.current;
            Vector2 movement = keyboard == null ? Vector2.zero : new Vector2(
                (keyboard.dKey.isPressed ? 1 : 0) - (keyboard.aKey.isPressed ? 1 : 0),
                (keyboard.wKey.isPressed ? 1 : 0) - (keyboard.sKey.isPressed ? 1 : 0));
            if (gamepad != null) movement += gamepad.leftStick.ReadValue();
            return new SimulationRecordingContext {
                TargetPosition = target.position,
                HasCamera = camera != null,
                CameraPosition = camera != null ? camera.transform.position : Vector3.zero,
                CameraForward = camera != null ? camera.transform.forward : Vector3.zero,
                CameraFieldOfView = camera != null ? camera.fieldOfView : 0,
                MoveInput = Vector2.ClampMagnitude(movement, 1),
                JumpPressed = (keyboard != null && keyboard.spaceKey.wasPressedThisFrame)
                    || (gamepad != null && gamepad.buttonSouth.wasPressedThisFrame),
                LookHeld = mouse != null && mouse.rightButton.isPressed,
                MouseHeld = mouse != null && mouse.leftButton.isPressed,
                MousePosition = mouse != null ? mouse.position.ReadValue() : Vector2.zero,
                ZoomScroll = mouse != null ? mouse.scroll.ReadValue().y : 0,
                WaterInputBlocked = blocked, ApicVisible = apicVisible, OceanVisible = oceanVisible,
                RequestedInteraction = requested
            };
        }

        public void Draw(OceanSimulation simulation)
        {
            float width = Mathf.Min(800, Screen.width - 24);
            var rect = new Rect(12, Mathf.Max(12, Screen.height - 94), width, 82);
            GUI.Box(rect, GUIContent.none);
            string status = simulation.IsRecording
                ? $"● 計測中 {simulation.RecordingSeconds:F0}秒  |  Ctrl+R：停止してZIPを保存"
                : "Ctrl+R：計測開始  |  Ctrl+O：保存フォルダを開く";
            GUI.Label(new Rect(rect.x + 10, rect.y + 6, width - 20, 22), status);
            string detail = error ?? (simulation.IsRecording ? "停止後、保存されたZIPを送ってください。"
                : simulation.LastRecordingArchive != null ? "送付用ZIP：" + simulation.LastRecordingArchive
                : "移動・視点・水への操作と、フレーム時間を記録します。");
            GUI.Label(new Rect(rect.x + 10, rect.y + 31, width - 20, 45), detail);
        }
    }
}
