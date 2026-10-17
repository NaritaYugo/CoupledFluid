using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace FluidSimulation
{
    // APIC storage dimensions are (x, vertical z, horizontal y) in shader space.
    internal sealed class SimulationTextures : IDisposable
    {
        public readonly RenderTexture cellMass;
        public readonly RenderTexture xMomentum, yMomentum, zMomentum;
        public readonly RenderTexture xWeight, yWeight, zWeight;
        public readonly RenderTexture xVelocity, yVelocity, zVelocity;
        public readonly RenderTexture divergence, rawDivergence, pressure, pressureCellType;

        public SimulationTextures(Vector3Int domain)
        {
            // OceanSimulation already converts the Unity-space domain to shader axes.
            var cells = new Vector3Int(domain.x, domain.z, domain.y);
            try
            {
                cellMass = Create(cells, GraphicsFormat.R32_SInt, "APIC cell mass");
                xMomentum = Create(cells + Vector3Int.right, GraphicsFormat.R32_SInt, "APIC X momentum");
                yMomentum = Create(cells + Vector3Int.up, GraphicsFormat.R32_SInt, "APIC Y momentum");
                zMomentum = Create(cells + new Vector3Int(0, 0, 1), GraphicsFormat.R32_SInt, "APIC Z momentum");
                xWeight = Create(cells + Vector3Int.right, GraphicsFormat.R32_SInt, "APIC X weight");
                yWeight = Create(cells + Vector3Int.up, GraphicsFormat.R32_SInt, "APIC Y weight");
                zWeight = Create(cells + new Vector3Int(0, 0, 1), GraphicsFormat.R32_SInt, "APIC Z weight");
                xVelocity = Create(cells + Vector3Int.right, GraphicsFormat.R32_SFloat, "APIC X velocity");
                yVelocity = Create(cells + Vector3Int.up, GraphicsFormat.R32_SFloat, "APIC Y velocity");
                zVelocity = Create(cells + new Vector3Int(0, 0, 1), GraphicsFormat.R32_SFloat, "APIC Z velocity");
                divergence = Create(cells, GraphicsFormat.R32_SFloat, "APIC pressure RHS");
                rawDivergence = Create(cells, GraphicsFormat.R32_SFloat, "APIC raw divergence");
                pressure = Create(cells, GraphicsFormat.R32_SFloat, "APIC pressure");
                pressureCellType = Create(cells, GraphicsFormat.R32_UInt, "APIC pressure cell type");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal static RenderTexture Create(Vector3Int size, GraphicsFormat format, string name)
        {
            if (!SystemInfo.IsFormatSupported(format, GraphicsFormatUsage.LoadStore))
                throw new NotSupportedException($"3D APIC texture format {format} is not supported on this GPU.");
            var descriptor = new RenderTextureDescriptor(size.x, size.y)
            {
                dimension = TextureDimension.Tex3D,
                volumeDepth = size.z,
                graphicsFormat = format,
                enableRandomWrite = true,
                depthBufferBits = 0,
                msaaSamples = 1,
                useMipMap = false
            };
            var texture = new RenderTexture(descriptor)
            {
                name = name,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            if (!texture.Create())
            {
                UnityEngine.Object.Destroy(texture);
                throw new InvalidOperationException($"Could not create {name}.");
            }
            return texture;
        }

        public void Dispose()
        {
            Release(cellMass);
            Release(xMomentum); Release(yMomentum); Release(zMomentum);
            Release(xWeight); Release(yWeight); Release(zWeight);
            Release(xVelocity); Release(yVelocity); Release(zVelocity);
            Release(divergence); Release(rawDivergence); Release(pressure); Release(pressureCellType);
        }

        private static void Release(RenderTexture texture)
        {
            if (texture == null) return;
            texture.Release();
            UnityEngine.Object.Destroy(texture);
        }
    }
}
