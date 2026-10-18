using FluidSimulation;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// Unity 6 / URP 17 の Render Graph へ APIC 粒子の表面描画を登録する。
public sealed class APICScreenSpaceRendererFeature : ScriptableRendererFeature
{
    [SerializeField] private Shader screenSpaceShader;
    private Material material;
    private ScreenSpacePass pass;

    public override void Create()
    {
        if (screenSpaceShader == null)
            screenSpaceShader = Shader.Find("Hidden/REIMU/APICScreenSpace");
        if (screenSpaceShader == null) return;

        material = CoreUtils.CreateEngineMaterial(screenSpaceShader);
        pass = new ScreenSpacePass(material)
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing
        };
        pass.ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Color);
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        if (pass == null || OceanSurfaceRenderer.ActiveScreenSpace == null ||
            !OceanSurfaceRenderer.ActiveScreenSpace.HasScreenSpaceParticles ||
            renderingData.cameraData.cameraType != CameraType.Game)
            return;
        renderer.EnqueuePass(pass);
    }

    protected override void Dispose(bool disposing)
    {
        CoreUtils.Destroy(material);
        material = null;
        pass = null;
    }

    private sealed class ScreenSpacePass : ScriptableRenderPass
    {
        private static readonly int DepthId = Shader.PropertyToID("_SSFRFilteredDepth");
        private static readonly int ThicknessId = Shader.PropertyToID("_SSFRThickness");
        private readonly Material material;

        private sealed class ParticleData
        {
            internal Material material;
            internal ComputeBuffer args;
            internal int shaderPass;
        }

        private sealed class BlitData
        {
            internal Material material;
            internal TextureHandle source;
            internal int shaderPass;
        }

        private sealed class SplashData
        {
            internal Material material;
            internal ComputeBuffer args;
        }

        internal ScreenSpacePass(Material material) => this.material = material;

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            OceanSurfaceRenderer surface = OceanSurfaceRenderer.ActiveScreenSpace;
            if (surface == null) return;
            SimulationState state = surface.State;
            if (state.buffers.apicParticle == null || state.buffers.activeParticleList == null ||
                state.buffers.splashDrawArgs == null || state.textures.sweStateRead == null ||
                state.terrainHeightMap == null)
                return;

            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            if (resources.isActiveTargetBackBuffer) return;
            UniversalCameraData camera = frameData.Get<UniversalCameraData>();
            int width = Mathf.Max(1, camera.cameraTargetDescriptor.width / 2);
            int height = Mathf.Max(1, camera.cameraTargetDescriptor.height / 2);

            BindSurface(state, surface, width, height);

            var depthDesc = new TextureDesc(width, height)
            {
                colorFormat = GraphicsFormat.R32G32_SFloat,
                filterMode = FilterMode.Bilinear,
                clearBuffer = true,
                clearColor = Color.clear,
                name = "APIC SSFR depth and coverage"
            };
            var thicknessDesc = new TextureDesc(width, height)
            {
                colorFormat = GraphicsFormat.R16_SFloat,
                filterMode = FilterMode.Bilinear,
                clearBuffer = true,
                clearColor = Color.clear,
                name = "APIC SSFR thickness"
            };
            var zDesc = new TextureDesc(width, height)
            {
                depthBufferBits = DepthBits.Depth24,
                clearBuffer = true,
                name = "APIC SSFR nearest particle"
            };
            TextureHandle particleDepth = renderGraph.CreateTexture(depthDesc);
            TextureHandle thickness = renderGraph.CreateTexture(thicknessDesc);
            TextureHandle nearest = renderGraph.CreateTexture(zDesc);

            using (var builder = renderGraph.AddRasterRenderPass<ParticleData>("APIC SSFR particle depth", out var data))
            {
                data.material = material;
                data.args = state.buffers.splashDrawArgs;
                data.shaderPass = 0;
                builder.SetRenderAttachment(particleDepth, 0);
                builder.SetRenderAttachmentDepth(nearest);
                builder.SetRenderFunc((ParticleData d, RasterGraphContext context) =>
                    context.cmd.DrawProceduralIndirect(Matrix4x4.identity, d.material, d.shaderPass,
                        MeshTopology.Triangles, d.args));
            }

            using (var builder = renderGraph.AddRasterRenderPass<ParticleData>("APIC SSFR particle thickness", out var data))
            {
                data.material = material;
                data.args = state.buffers.splashDrawArgs;
                data.shaderPass = 1;
                builder.SetRenderAttachment(thickness, 0);
                builder.AllowGlobalStateModification(true);
                builder.SetGlobalTextureAfterPass(thickness, ThicknessId);
                builder.SetRenderFunc((ParticleData d, RasterGraphContext context) =>
                    context.cmd.DrawProceduralIndirect(Matrix4x4.identity, d.material, d.shaderPass,
                        MeshTopology.Triangles, d.args));
            }

            depthDesc.clearBuffer = false;
            depthDesc.name = "APIC SSFR horizontal blur";
            TextureHandle horizontal = renderGraph.CreateTexture(depthDesc);
            depthDesc.name = "APIC SSFR vertical blur";
            TextureHandle smoothed = renderGraph.CreateTexture(depthDesc);
            AddBlit(renderGraph, "APIC SSFR horizontal blur", particleDepth, horizontal, 2);
            AddBlit(renderGraph, "APIC SSFR vertical blur", horizontal, smoothed, 3, DepthId);

            TextureHandle cameraColor = resources.activeColorTexture;
            var colorDesc = renderGraph.GetTextureDesc(cameraColor);
            colorDesc.name = "Camera color with APIC SSFR";
            colorDesc.clearBuffer = false;
            colorDesc.depthBufferBits = DepthBits.None;
            colorDesc.msaaSamples = MSAASamples.None;
            TextureHandle composite = renderGraph.CreateTexture(colorDesc);

            using (var builder = renderGraph.AddRasterRenderPass<BlitData>("APIC SSFR composite", out var data))
            {
                data.material = material;
                data.source = cameraColor;
                data.shaderPass = 4;
                builder.UseTexture(cameraColor);
                builder.UseTexture(smoothed);
                builder.UseTexture(thickness);
                if (resources.cameraDepthTexture.IsValid())
                    builder.UseTexture(resources.cameraDepthTexture);
                builder.SetRenderAttachment(composite, 0);
                builder.SetRenderFunc((BlitData d, RasterGraphContext context) =>
                    Blitter.BlitTexture(context.cmd, d.source, new Vector4(1, 1, 0, 0),
                        d.material, d.shaderPass));
            }
            resources.cameraColor = composite;

            if (surface.SplashMaterial != null)
            {
                using var builder = renderGraph.AddRasterRenderPass<SplashData>("APIC SSFR spray", out var data);
                data.material = surface.SplashMaterial;
                data.args = state.buffers.splashDrawArgs;
                builder.SetRenderAttachment(composite, 0, AccessFlags.ReadWrite);
                builder.SetRenderFunc((SplashData d, RasterGraphContext context) =>
                    context.cmd.DrawProceduralIndirect(Matrix4x4.identity, d.material, 0,
                        MeshTopology.Triangles, d.args));
            }
        }

        private void AddBlit(RenderGraph graph, string name, TextureHandle source,
            TextureHandle destination, int shaderPass, int globalId = 0)
        {
            using var builder = graph.AddRasterRenderPass<BlitData>(name, out var data);
            data.material = material;
            data.source = source;
            data.shaderPass = shaderPass;
            builder.UseTexture(source);
            builder.SetRenderAttachment(destination, 0);
            if (globalId != 0)
            {
                builder.AllowGlobalStateModification(true);
                builder.SetGlobalTextureAfterPass(destination, globalId);
            }
            builder.SetRenderFunc((BlitData d, RasterGraphContext context) =>
                Blitter.BlitTexture(context.cmd, d.source, new Vector4(1, 1, 0, 0),
                    d.material, d.shaderPass));
        }

        private void BindSurface(SimulationState state, OceanSurfaceRenderer surface, int width, int height)
        {
            material.SetBuffer("_ApicParticle", state.buffers.apicParticle);
            material.SetBuffer("_ActiveParticleListRead", state.buffers.activeParticleList);
            material.SetFloat("_SSFRParticleRadius", state.settings.Surface.ParticleRadius);
            material.SetFloat("_SSFRBlurRadius", state.settings.Surface.ScreenSpaceBlurRadius);
            material.SetFloat("_SSFRDepthEdgeScale", Mathf.Max(state.settings.Surface.ParticleRadius,
                state.dxApic * 0.75f));
            material.SetFloat("_SSFROpacity", surface.FluidMaterial != null &&
                surface.FluidMaterial.HasProperty("_SSFROpacity")
                ? surface.FluidMaterial.GetFloat("_SSFROpacity") : 0.85f);
            material.SetVector("_SSFRInvSize", new Vector4(1f / width, 1f / height, width, height));
            material.SetTexture("_SweStateRead", state.textures.sweStateRead);
            material.SetTexture("TerrainHeightMap", state.terrainHeightMap);
            material.SetVector("_WorldOffset", state.worldOffset);
            material.SetVector("_SweGridRes", new Vector4(state.sweGridRes.x, state.sweGridRes.y, 0, 0));
            material.SetFloat("_dxSwe", state.dxSwe);

            if (state.fftOcean != null && state.fftOcean.IsReady)
            {
                material.SetTexture("FFT_DispLOD0", state.fftOcean.GetDisplacement(0));
                material.SetTexture("FFT_DispLOD1", state.fftOcean.GetDisplacement(1));
                material.SetTexture("FFT_DispLOD2", state.fftOcean.GetDisplacement(2));
                material.SetFloat("FFT_Size0", state.fftOcean.GetDomainSize(0));
                material.SetFloat("FFT_Size1", state.fftOcean.GetDomainSize(1));
                material.SetFloat("FFT_Size2", state.fftOcean.GetDomainSize(2));
            }

            Material ocean = surface.OceanMaterial;
            Material foam = surface.FluidMaterial;
            if (ocean != null)
            {
                material.SetColor("_WaterColor", ocean.GetColor("_WaterColor"));
                material.SetFloat("_ReflectionStrength", ocean.GetFloat("_ReflectionStrength"));
                material.SetFloat("_SkyReflectionRotation", ocean.GetFloat("_SkyReflectionRotation"));
                material.SetTexture("_SkyReflectionTex", ocean.GetTexture("_SkyReflectionTex"));
            }
            if (foam != null)
            {
                material.SetColor("_FoamColor", foam.GetColor("_FoamColor"));
                material.SetFloat("_FoamBrightness", foam.GetFloat("_FoamBrightness"));
                material.SetFloat("_APICFoamIntensity", foam.GetFloat("_APICFoamIntensity"));
            }
        }
    }
}
