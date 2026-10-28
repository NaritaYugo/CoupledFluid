using FluidSimulation;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// シミュレーションの生存一覧は変更せず、カメラごとの描画用一覧を作る。
internal sealed class ApicScreenSpaceParticles
{
    private static readonly int FrustumPlanesId = Shader.PropertyToID("_ParticleFrustumPlanes");

    internal readonly struct Work
    {
        internal readonly BufferHandle liquid, foam, arguments;
        internal Work(BufferHandle liquid, BufferHandle foam, BufferHandle arguments)
        { this.liquid = liquid; this.foam = foam; this.arguments = arguments; }
    }

    private sealed class PassData
    {
        internal ComputeShader shader;
        internal int reset, classify, finish, densityWidth;
        internal ComputeBuffer particles, activeList, activeCount, dispatchArgs;
        internal TextureHandle density;
        internal BufferHandle liquid, foam, counts, arguments;
        internal Matrix4x4 view;
        internal Vector4 appearance;
        internal bool cull;
        internal readonly Vector4[] planes = new Vector4[6];
    }

    internal Work Build(RenderGraph graph, SimulationState state, Material material,
        TextureHandle density, UniversalCameraData camera)
    {
        int capacity = state.settings.Domain.ParticleCapacity;
        BufferHandle liquid = graph.CreateBuffer(new BufferDesc(capacity, sizeof(uint))
            { name = "APIC SSFR liquid particles" });
        BufferHandle foam = graph.CreateBuffer(new BufferDesc(capacity, sizeof(uint))
            { name = "APIC SSFR foam particles" });
        BufferHandle counts = graph.CreateBuffer(new BufferDesc(2, sizeof(uint))
            { name = "APIC SSFR particle counts" });
        BufferHandle arguments = graph.CreateBuffer(new BufferDesc(8, sizeof(uint),
            GraphicsBuffer.Target.IndirectArguments) { name = "APIC SSFR particle draw arguments" });

        using var builder = graph.AddComputePass<PassData>("APIC SSFR classify visible particles", out var data,
            state.gpuTimings.GetSampler(SimulationGpuTimings.Stage.SsfrClassify));
        data.shader = state.apicCS;
        data.reset = state.apicKernels.ResetScreenParticles;
        data.classify = state.apicKernels.ClassifyScreenParticles;
        data.finish = state.apicKernels.FinishScreenParticles;
        data.particles = state.buffers.apicParticle;
        data.activeList = state.buffers.activeParticleList;
        data.activeCount = state.buffers.activeParticleCount;
        data.dispatchArgs = state.buffers.particleDispatchArgs;
        data.density = density;
        data.densityWidth = state.textures.apicSurfaceDensity.width;
        data.liquid = liquid; data.foam = foam; data.counts = counts; data.arguments = arguments;
        data.appearance = new Vector4(material.GetFloat("_SSFRParticleRadius"),
            material.GetFloat("_SSFRDensityThreshold"), material.GetFloat("_SSFRSprayRadiusScale"),
            material.GetFloat("_SSFRFoamConnectionScale"));
        data.view = camera.GetViewMatrix();
        // ステレオ描画では片眼の視錐台で他方の粒子を消さず、種類の分類だけを行う。
        data.cull = !camera.camera.stereoEnabled;
        // 描画と同じGPU射影を使い、上下反転・ジッターを含む画面端に合わせる。
        // 平面の正規化は不要。距離とビルボードの広がりに同じ係数が掛かる。
        // SSFRの描画先は常にRenderTexture。互換モード用のGetGPUProjectionMatrix()は使わない。
        Matrix4x4 projection = GL.GetGPUProjectionMatrix(camera.GetProjectionMatrix(), true);
        Vector4 x = projection.GetRow(0), y = projection.GetRow(1);
        Vector4 z = projection.GetRow(2), w = projection.GetRow(3);
        data.planes[0] = w + x; data.planes[1] = w - x;
        data.planes[2] = w + y; data.planes[3] = w - y;
        bool openGL = SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLCore ||
            SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLES3;
        data.planes[4] = openGL ? w + z : z;
        data.planes[5] = w - z;

        builder.UseTexture(density);
        builder.UseBuffer(liquid, AccessFlags.Write);
        builder.UseBuffer(foam, AccessFlags.Write);
        builder.UseBuffer(counts, AccessFlags.ReadWrite);
        builder.UseBuffer(arguments, AccessFlags.Write);
        builder.SetRenderFunc((PassData d, ComputeGraphContext context) =>
        {
            var cmd = context.cmd;
            cmd.SetComputeBufferParam(d.shader, d.reset, "_ScreenParticleCounts", d.counts);
            cmd.DispatchCompute(d.shader, d.reset, 1, 1, 1);

            cmd.SetComputeFloatParam(d.shader, "_SSFRParticleRadius", d.appearance.x);
            cmd.SetComputeFloatParam(d.shader, "_SSFRDensityThreshold", d.appearance.y);
            cmd.SetComputeFloatParam(d.shader, "_SSFRSprayRadiusScale", d.appearance.z);
            cmd.SetComputeFloatParam(d.shader, "_SSFRFoamConnectionScale", d.appearance.w);
            cmd.SetComputeIntParam(d.shader, "_ApicSurfaceDensityWidth", d.densityWidth);
            cmd.SetComputeIntParam(d.shader, "_CullScreenParticles", d.cull ? 1 : 0);
            cmd.SetComputeMatrixParam(d.shader, "_ParticleViewMatrix", d.view);
            cmd.SetComputeVectorArrayParam(d.shader, FrustumPlanesId, d.planes);
            cmd.SetComputeBufferParam(d.shader, d.classify, "_ApicParticleRead", d.particles);
            cmd.SetComputeBufferParam(d.shader, d.classify, "_ActiveParticleListRead", d.activeList);
            cmd.SetComputeBufferParam(d.shader, d.classify, "_ActiveParticleCount", d.activeCount);
            cmd.SetComputeTextureParam(d.shader, d.classify, "_ApicSurfaceDensityRead", d.density);
            cmd.SetComputeBufferParam(d.shader, d.classify, "_LiquidParticles", d.liquid);
            cmd.SetComputeBufferParam(d.shader, d.classify, "_FoamParticles", d.foam);
            cmd.SetComputeBufferParam(d.shader, d.classify, "_ScreenParticleCounts", d.counts);
            cmd.DispatchCompute(d.shader, d.classify, d.dispatchArgs, 0);

            cmd.SetComputeBufferParam(d.shader, d.finish, "_ScreenParticleCounts", d.counts);
            cmd.SetComputeBufferParam(d.shader, d.finish, "_ScreenParticleDrawArgs", d.arguments);
            cmd.DispatchCompute(d.shader, d.finish, 1, 1, 1);
        });
        return new Work(liquid, foam, arguments);
    }
}
