using UnityEngine;

namespace FluidSimulation
{
    // 入力機器に依存せず、ワールドの水平面上で水への操作を表す。
    public readonly struct WaterInteraction
    {
        public readonly Vector2 Position, Velocity;
        public readonly bool Active;

        public WaterInteraction(Vector2 position, Vector2 velocity, bool active)
        {
            Position = position;
            Velocity = velocity;
            Active = active;
        }
    }
}
