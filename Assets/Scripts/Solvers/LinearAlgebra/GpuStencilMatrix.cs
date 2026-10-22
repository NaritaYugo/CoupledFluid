using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
namespace FluidSimulation
{
    public sealed class GpuStencilMatrix : IGpuLinearOperator, IDisposable
    {
        public int Count { get; }
        public Vector3Int Size { get; }
        public RenderTexture Coefficients { get; private set; }
        private readonly ComputeShader shader;
        private readonly int multiply, diagonal;
        private bool disposed;
        public GpuStencilMatrix(Vector3Int size, ComputeShader shaderAsset)
        {
            if (shaderAsset == null) throw new ArgumentNullException(nameof(shaderAsset));
            if (size.x < 1 || size.y < 1 || size.z < 1) throw new ArgumentOutOfRangeException(nameof(size));
            Count = checked(size.x * size.y * size.z);
            Size = size;
            if (Count > 256 * 65535) throw new ArgumentOutOfRangeException(nameof(size));
            try
            {
                shader = UnityEngine.Object.Instantiate(shaderAsset);
                multiply = RequiredKernel.Find(shader, "Multiply"); diagonal = RequiredKernel.Find(shader, "ExtractDiagonal");
                Coefficients = GpuTextureFactory.Create(size, GraphicsFormat.R32G32B32A32_SFloat, "APIC pressure matrix");
                shader.SetInts("_Size", size.x, size.y, size.z); shader.SetInt("_Count", Count);
            }
            catch { Dispose(); throw; }
        }
        public void Multiply(RenderTexture input, RenderTexture output)
        {
            Check(input); Check(output);
            if (ReferenceEquals(input, output)) throw new ArgumentException("Multiply cannot alias input/output.");
            shader.SetTexture(multiply, "_Coefficients", Coefficients);
            shader.SetTexture(multiply, "_Input", input); shader.SetTexture(multiply, "_Output", output);
            shader.Dispatch(multiply, (Count + 255) / 256, 1, 1);
        }
        public void ExtractDiagonal(RenderTexture output)
        {
            Check(output);
            shader.SetTexture(diagonal, "_Coefficients", Coefficients); shader.SetTexture(diagonal, "_Output", output);
            shader.Dispatch(diagonal, (Count + 255) / 256, 1, 1);
        }
        private void Check(RenderTexture texture)
        {
            if (disposed) throw new ObjectDisposedException(nameof(GpuStencilMatrix));
            if (texture == null || texture.dimension != UnityEngine.Rendering.TextureDimension.Tex3D ||
                texture.width != Size.x || texture.height != Size.y || texture.volumeDepth != Size.z)
                throw new ArgumentException("Volume size mismatch.");
        }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            if (Coefficients != null) { Coefficients.Release(); UnityEngine.Object.Destroy(Coefficients); Coefficients = null; }
            UnityEngine.Object.Destroy(shader);
        }
    }
}
