using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace FluidSimulation
{
    // 物理モデルに依存しない、GPU読み書き用テクスチャの生成。
    internal static class GpuTextureFactory
    {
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
                throw new NotSupportedException($"2D simulation texture format {format} is not supported on this GPU.");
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
    }
}
