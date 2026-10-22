using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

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
        public readonly RenderTexture sweOptics;
        public readonly RenderTexture sweSignalSpeedPartials;
        public readonly RenderTexture deltaH, deltaHu, deltaHv;
        public readonly RenderTexture sweDiagnosticEvents, sublimationDiagnosticEvents;
        public SimulationTextures(Vector3Int domain, Vector2Int sweSize)
        {
            // OceanSimulationから渡される領域はUnity座標系なので、ここでシェーダーの軸順に変換する
            var cells = new Vector3Int(domain.x, domain.z, domain.y);
            try
            {
                cellMass = GpuTextureFactory.Create(cells, GraphicsFormat.R32_SInt, "APIC cell mass");
                xMomentum = GpuTextureFactory.Create(cells + Vector3Int.right, GraphicsFormat.R32_SInt, "APIC X momentum");
                yMomentum = GpuTextureFactory.Create(cells + Vector3Int.up, GraphicsFormat.R32_SInt, "APIC Y momentum");
                zMomentum = GpuTextureFactory.Create(cells + new Vector3Int(0, 0, 1), GraphicsFormat.R32_SInt, "APIC Z momentum");
                xWeight = GpuTextureFactory.Create(cells + Vector3Int.right, GraphicsFormat.R32_SInt, "APIC X weight");
                yWeight = GpuTextureFactory.Create(cells + Vector3Int.up, GraphicsFormat.R32_SInt, "APIC Y weight");
                zWeight = GpuTextureFactory.Create(cells + new Vector3Int(0, 0, 1), GraphicsFormat.R32_SInt, "APIC Z weight");
                xVelocity = GpuTextureFactory.Create(cells + Vector3Int.right, GraphicsFormat.R32_SFloat, "APIC X velocity");
                yVelocity = GpuTextureFactory.Create(cells + Vector3Int.up, GraphicsFormat.R32_SFloat, "APIC Y velocity");
                zVelocity = GpuTextureFactory.Create(cells + new Vector3Int(0, 0, 1), GraphicsFormat.R32_SFloat, "APIC Z velocity");
                divergence = GpuTextureFactory.Create(cells, GraphicsFormat.R32_SFloat, "APIC pressure RHS");
                rawDivergence = GpuTextureFactory.Create(cells, GraphicsFormat.R32_SFloat, "APIC raw divergence");
                pressure = GpuTextureFactory.Create(cells, GraphicsFormat.R32_SFloat, "APIC pressure");
                pressureCellType = GpuTextureFactory.Create(cells, GraphicsFormat.R32_UInt, "APIC pressure cell type");
                sweStateRead = GpuTextureFactory.Create(sweSize, GraphicsFormat.R32G32B32A32_SFloat, "SWE state read");
                sweStateWrite = GpuTextureFactory.Create(sweSize, GraphicsFormat.R32G32B32A32_SFloat, "SWE state write");
                // 傾き2成分・水面高さ・尾根側を正とした曲率。描画側で補間して使う
                sweOptics = GpuTextureFactory.Create(sweSize, GraphicsFormat.R16G16B16A16_SFloat, "SWE surface optics");
                sweOptics.filterMode = FilterMode.Bilinear;
                var sweGroups = new Vector2Int((sweSize.x + 7) / 8, (sweSize.y + 7) / 8);
                sweSignalSpeedPartials = GpuTextureFactory.Create(sweGroups, GraphicsFormat.R32_SFloat, "SWE signal speed partials");
                deltaH = GpuTextureFactory.Create(sweSize, GraphicsFormat.R32_SInt, "SWE height transfer");
                deltaHu = GpuTextureFactory.Create(sweSize, GraphicsFormat.R32_SInt, "SWE X momentum transfer");
                deltaHv = GpuTextureFactory.Create(sweSize, GraphicsFormat.R32_SInt, "SWE Y momentum transfer");
                sweDiagnosticEvents = GpuTextureFactory.Create(sweSize, GraphicsFormat.R32G32B32A32_SFloat, "SWE diagnostic events");
                sublimationDiagnosticEvents = GpuTextureFactory.Create(sweSize, GraphicsFormat.R32_SFloat, "SWE sublimation events");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            Release(cellMass);
            Release(xMomentum); Release(yMomentum); Release(zMomentum);
            Release(xWeight); Release(yWeight); Release(zWeight);
            Release(xVelocity); Release(yVelocity); Release(zVelocity);
            Release(divergence); Release(rawDivergence); Release(pressure); Release(pressureCellType);
            Release(sweStateRead); Release(sweStateWrite);
            Release(sweOptics);
            Release(sweSignalSpeedPartials);
            Release(deltaH); Release(deltaHu); Release(deltaHv);
            Release(sweDiagnosticEvents); Release(sublimationDiagnosticEvents);
        }

        private static void Release(RenderTexture texture)
        {
            if (texture == null) return;
            texture.Release();
            UnityEngine.Object.Destroy(texture);
        }
    }
}
