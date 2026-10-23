using UnityEngine;

namespace FluidSimulation
{
    // 入力機器に依存せず、ワールドの水平面上で水への操作を表す
    public readonly struct WaterInteraction
    {
        public readonly Vector2 Position, Velocity;
        public readonly bool Active;

        // ブラシ中心が領域外でも、半径がセル中心へ届いていれば有効にする。
        internal bool IntersectsGrid(Vector2 origin, Vector2Int size, float cellSize, float radius)
        {
            if (!Active || !float.IsFinite(Position.x) || !float.IsFinite(Position.y) ||
                !float.IsFinite(Velocity.x) || !float.IsFinite(Velocity.y)) return false;
            Vector2 cell = (Position - origin) / cellSize - Vector2.one * 0.5f;
            cell.x = Mathf.Clamp(Mathf.Round(cell.x), 0, size.x - 1);
            cell.y = Mathf.Clamp(Mathf.Round(cell.y), 0, size.y - 1);
            Vector2 nearestCenter = origin + (cell + Vector2.one * 0.5f) * cellSize;
            return (Position - nearestCenter).sqrMagnitude < radius * radius;
        }

        public WaterInteraction(Vector2 position, Vector2 velocity, bool active)
        {
            Position = position;
            Velocity = velocity;
            Active = active;
        }
    }
}
