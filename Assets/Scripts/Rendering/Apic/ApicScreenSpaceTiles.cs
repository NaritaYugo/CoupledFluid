using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

// 画面上の活動領域はカメラごと・フレームごとにGPU上で求める。
// 物理格子の活動領域とは独立なので、領域外の弾道粒子も描画対象になる。
internal sealed class ApicScreenSpaceTiles
{
    internal readonly struct Work
    {
        internal readonly TextureHandle tiles, mask;
        internal readonly BufferHandle arguments;
        internal Work(TextureHandle tiles, TextureHandle mask, BufferHandle arguments)
        { this.tiles = tiles; this.mask = mask; this.arguments = arguments; }
        internal bool IsValid => tiles.IsValid();
    }

    private sealed class PassData
    {
        internal ComputeShader shader;
        internal int reset, find, finish, width, height, columns, rows;
        internal TextureHandle depth, tiles, mask;
        internal BufferHandle counter, arguments;
    }

    private readonly ComputeShader shader;
    private readonly int reset, find, finish;

    internal ApicScreenSpaceTiles(ComputeShader shader)
    {
        this.shader = shader;
        reset = shader.FindKernel("ResetTiles");
        find = shader.FindKernel("FindTiles");
        finish = shader.FindKernel("FinishTiles");
    }

    internal Work Build(RenderGraph graph, TextureHandle particleDepth, int width, int height, ProfilingSampler sampler)
    {
        int columns = (width + 15) / 16;
        int rows = (height + 15) / 16;
        TextureHandle tiles = graph.CreateTexture(new TextureDesc(columns, rows)
        {
            colorFormat = GraphicsFormat.R32G32_UInt,
            enableRandomWrite = true,
            name = "APIC SSFR screen tile list"
        });
        TextureHandle mask = graph.CreateTexture(new TextureDesc(columns, rows)
        {
            colorFormat = GraphicsFormat.R32_UInt,
            enableRandomWrite = true,
            name = "APIC SSFR screen tile mask"
        });
        BufferHandle counter = graph.CreateBuffer(new BufferDesc(1, sizeof(uint))
            { name = "APIC SSFR screen tile count" });
        BufferHandle arguments = graph.CreateBuffer(new BufferDesc(4, sizeof(uint),
            GraphicsBuffer.Target.IndirectArguments) { name = "APIC SSFR tile draw arguments" });

        using var builder = graph.AddComputePass<PassData>("APIC SSFR find screen tiles", out var data, sampler);
        data.shader = shader; data.reset = reset; data.find = find; data.finish = finish;
        data.width = width; data.height = height; data.columns = columns; data.rows = rows;
        data.depth = particleDepth; data.tiles = tiles; data.mask = mask;
        data.counter = counter; data.arguments = arguments;
        builder.UseTexture(particleDepth);
        builder.UseTexture(tiles, AccessFlags.Write);
        builder.UseTexture(mask, AccessFlags.Write);
        builder.UseBuffer(counter, AccessFlags.ReadWrite);
        builder.UseBuffer(arguments, AccessFlags.Write);
        builder.SetRenderFunc((PassData d, ComputeGraphContext context) =>
        {
            var cmd = context.cmd;
            cmd.SetComputeIntParams(d.shader, "_ScreenSize", d.width, d.height);
            cmd.SetComputeIntParam(d.shader, "_TilesWidth", d.columns);
            cmd.SetComputeBufferParam(d.shader, d.reset, "_TileCounter", d.counter);
            cmd.DispatchCompute(d.shader, d.reset, 1, 1, 1);
            cmd.SetComputeTextureParam(d.shader, d.find, "_ParticleDepth", d.depth);
            cmd.SetComputeTextureParam(d.shader, d.find, "_ScreenTiles", d.tiles);
            cmd.SetComputeTextureParam(d.shader, d.find, "_ScreenTileMask", d.mask);
            cmd.SetComputeBufferParam(d.shader, d.find, "_TileCounter", d.counter);
            cmd.DispatchCompute(d.shader, d.find, d.columns, d.rows, 1);
            cmd.SetComputeBufferParam(d.shader, d.finish, "_TileCounter", d.counter);
            cmd.SetComputeBufferParam(d.shader, d.finish, "_TileDrawArgs", d.arguments);
            cmd.DispatchCompute(d.shader, d.finish, 1, 1, 1);
        });
        return new Work(tiles, mask, arguments);
    }
}
