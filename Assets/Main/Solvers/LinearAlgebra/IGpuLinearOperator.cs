using UnityEngine;
namespace FluidSimulation
{
    /// <summary>GPU-only square operator. PCG requires SPD and a positive diagonal.
    /// Multiply must use separate input/output 3D textures. No CPU readback.</summary>
    public interface IGpuLinearOperator
    {
        int Count { get; }
        Vector3Int Size { get; }
        void Multiply(RenderTexture input, RenderTexture output);
        void ExtractDiagonal(RenderTexture output);
    }
}
