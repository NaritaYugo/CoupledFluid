using UnityEngine;

namespace FluidSimulation
{
    // 入力やカメラの取得は呼び出し側で行い、計測側にはそのフレームの状態を渡す。
    public struct SimulationRecordingContext
    {
        public Vector3 TargetPosition, CameraPosition, CameraForward;
        public float CameraFieldOfView, ZoomScroll;
        public Vector2 MoveInput, MousePosition;
        public bool HasCamera, JumpPressed, LookHeld, MouseHeld, WaterInputBlocked;
        public bool ApicVisible, OceanVisible;
        public WaterInteraction RequestedInteraction;
    }
}
