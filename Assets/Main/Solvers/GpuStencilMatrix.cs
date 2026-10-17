using System;
using UnityEngine;
namespace FluidSimulation
{
    public sealed class GpuStencilMatrix : IGpuLinearOperator, IDisposable
    {
        public int Count { get; }
        public ComputeBuffer Coefficients { get; private set; }
        private readonly ComputeShader shader;
        private readonly int multiply, diagonal;
        private bool disposed;
        public GpuStencilMatrix(Vector3Int size)
        {
            if (size.x < 1 || size.y < 1 || size.z < 1) throw new ArgumentOutOfRangeException(nameof(size));
            Count = checked(size.x * size.y * size.z);
            if (Count > 256 * 65535) throw new ArgumentOutOfRangeException(nameof(size));
            try
            {
                shader = UnityEngine.Object.Instantiate(Resources.Load<ComputeShader>("LinearSolvers/StencilMatrix"));
                multiply = RequiredKernel.Find(shader, "Multiply"); diagonal = RequiredKernel.Find(shader, "ExtractDiagonal");
                Coefficients = new ComputeBuffer(Count, sizeof(float) * 4);
                shader.SetInts("_Size", size.x, size.y, size.z); shader.SetInt("_Count", Count);
            }
            catch { Dispose(); throw; }
        }
        public void Multiply(ComputeBuffer input, ComputeBuffer output)
        {
            Check(input); Check(output);
            if (ReferenceEquals(input, output)) throw new ArgumentException("Multiply cannot alias input/output.");
            shader.SetBuffer(multiply, "_Coefficients", Coefficients);
            shader.SetBuffer(multiply, "_Input", input); shader.SetBuffer(multiply, "_Output", output);
            shader.Dispatch(multiply, (Count + 255) / 256, 1, 1);
        }
        public void ExtractDiagonal(ComputeBuffer output)
        {
            Check(output);
            shader.SetBuffer(diagonal, "_Coefficients", Coefficients); shader.SetBuffer(diagonal, "_Output", output);
            shader.Dispatch(diagonal, (Count + 255) / 256, 1, 1);
        }
        private void Check(ComputeBuffer buffer)
        {
            if (disposed) throw new ObjectDisposedException(nameof(GpuStencilMatrix));
            if (buffer == null || buffer.count != Count || buffer.stride != 4) throw new ArgumentException("Vector size/stride mismatch.");
        }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            Coefficients?.Release(); Coefficients = null; UnityEngine.Object.Destroy(shader);
        }
    }
}
