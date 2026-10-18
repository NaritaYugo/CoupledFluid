using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace FluidSimulation
{
    // APICの保存領域はシェーダー座標系で (x, 鉛直z, 水平y) の順に配置する。
    internal sealed class SimulationTextures : IDisposable
    {
        public readonly RenderTexture cellMass;
        public readonly RenderTexture xMomentum, yMomentum, zMomentum;
        public readonly RenderTexture xWeight, yWeight, zWeight;
        public readonly RenderTexture xVelocity, yVelocity, zVelocity;
        public readonly RenderTexture divergence, rawDivergence, pressure, pressureCellType;
        public RenderTexture sweStateRead, sweStateWrite;
        public readonly RenderTexture deltaH, deltaHu, deltaHv;
        public readonly RenderTexture sweDiagnosticEvents, sublimationDiagnosticEvents;
        public readonly RenderTexture sweColumnHeight;
        public readonly RenderTexture voxelDensity, voxelFinalDensity;

        public SimulationTextures(Vector3Int domain, Vector2Int sweSize, Vector3Int voxelSize, bool useVoxelSurface)
        {
            // OceanSimulationから渡される領域はUnity座標系なので、ここでシェーダーの軸順に変換する。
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
                sweStateRead = Create(sweSize, GraphicsFormat.R32G32B32A32_SFloat, "SWE state read");
                sweStateWrite = Create(sweSize, GraphicsFormat.R32G32B32A32_SFloat, "SWE state write");
                deltaH = Create(sweSize, GraphicsFormat.R32_SInt, "SWE height transfer");
                deltaHu = Create(sweSize, GraphicsFormat.R32_SInt, "SWE X momentum transfer");
                deltaHv = Create(sweSize, GraphicsFormat.R32_SInt, "SWE Y momentum transfer");
                sweDiagnosticEvents = Create(sweSize, GraphicsFormat.R32G32B32A32_SFloat, "SWE diagnostic events");
                sublimationDiagnosticEvents = Create(sweSize, GraphicsFormat.R32_SFloat, "SWE sublimation events");
                if (useVoxelSurface)
                {
                    sweColumnHeight = Create(new Vector2Int(voxelSize.x, voxelSize.y), GraphicsFormat.R32_SFloat, "SWE voxel column height");
                    voxelDensity = Create(voxelSize, GraphicsFormat.R32_SInt, "Voxel density");
                    voxelFinalDensity = Create(voxelSize, GraphicsFormat.R32_SFloat, "Voxel final density");
                }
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
                throw new NotSupportedException($"3D simulation texture format {format} is not supported on this GPU.");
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

        internal static RenderTexture Create(Vector2Int size, GraphicsFormat format, string name)
        {
            if (!SystemInfo.IsFormatSupported(format, GraphicsFormatUsage.LoadStore))
                throw new NotSupportedException($"2D SWE texture format {format} is not supported on this GPU.");
            var descriptor = new RenderTextureDescriptor(size.x, size.y)
            {
                dimension = TextureDimension.Tex2D,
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
            Release(sweStateRead); Release(sweStateWrite);
            Release(deltaH); Release(deltaHu); Release(deltaHv);
            Release(sweDiagnosticEvents); Release(sublimationDiagnosticEvents);
            Release(sweColumnHeight);
            Release(voxelDensity); Release(voxelFinalDensity);
        }

        private static void Release(RenderTexture texture)
        {
            if (texture == null) return;
            texture.Release();
            UnityEngine.Object.Destroy(texture);
        }
    }
}
