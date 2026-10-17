using UnityEngine;
namespace FluidSimulation
{
    /// <summary>GPU-only square operator. PCG requires SPD and a positive diagonal.
    /// Multiply must use separate input/output buffers. No CPU readback in either method.</summary>
    public interface IGpuLinearOperator
    {
        int Count { get; }
        void Multiply(ComputeBuffer input, ComputeBuffer output);
        void ExtractDiagonal(ComputeBuffer output);
    }
}
