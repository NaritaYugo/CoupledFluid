using UnityEngine;
using UnityEngine.InputSystem;
namespace FluidSimulation
{
    public readonly struct WaterInteraction
    {
        public readonly Vector2 Position, Velocity;
        public readonly bool Active;
        public WaterInteraction(Vector2 position, Vector2 velocity, bool active)
        { Position = position; Velocity = velocity; Active = active; }
    }

    internal sealed class MouseWaterInteraction
    {
        private Vector3 previousPosition;
        private bool hasPreviousHit;
        public void Reset() => hasPreviousHit = false;
        public WaterInteraction Sample(Camera camera, float dt)
        {
            var mouse = Mouse.current;
            if (camera == null || mouse == null || !mouse.leftButton.isPressed || dt <= 0)
            { Reset(); return default; }
            Ray ray = camera.ScreenPointToRay(mouse.position.ReadValue());
            if (!new Plane(Vector3.up, Vector3.zero).Raycast(ray, out float distance))
            { Reset(); return default; }
            Vector3 hit = ray.GetPoint(distance);
            Vector3 velocity = hasPreviousHit ? (hit - previousPosition) / dt : Vector3.zero;
            previousPosition = hit;
            hasPreviousHit = true;
            var horizontal = new Vector2(velocity.x, velocity.z);
            return new WaterInteraction(new Vector2(hit.x, hit.z), horizontal, horizontal.sqrMagnitude > 0.01f);
        }
    }
}
