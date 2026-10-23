using FluidSimulation;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// Render Graph へ APIC 粒子の表面描画を登録
public sealed class ApicScreenSpaceRendererFeature : ScriptableRendererFeature
{
    [SerializeField] private Shader screenSpaceShader;
    [SerializeField] private ComputeShader screenTileShader;
    private Material material;
    private ScreenSpacePass pass;

    public override void Create()
    {
        pass?.Dispose();
        pass = null;
        CoreUtils.Destroy(material);
        material = null;
        if (screenSpaceShader == null)
            screenSpaceShader = Shader.Find("Hidden/REIMU/ApicScreenSpace");
        if (screenSpaceShader == null) return;

        material = CoreUtils.CreateEngineMaterial(screenSpaceShader);
        pass = new ScreenSpacePass(material, screenTileShader)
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
        pass?.Dispose();
        CoreUtils.Destroy(material);
        material = null;
        pass = null;
    }

    private sealed class ScreenSpacePass : ScriptableRenderPass
    {
        private static readonly int DepthId = Shader.PropertyToID("_SSFRFilteredDepth");
        private static readonly int ParticleDepthId = Shader.PropertyToID("_SSFRParticleDepth");
        private static readonly int ThicknessId = Shader.PropertyToID("_SSFRThickness");
        private static readonly int SceneDepthId = Shader.PropertyToID("_SSFRSceneDepth");
        private readonly Material material;
        private readonly ApicScreenSpaceTiles screenTiles;
        private RTHandle surfaceDensityHandle;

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
            internal TextureHandle sceneDepth;
            internal int shaderPass;
            internal ApicScreenSpaceTiles.Work work;
            internal bool copyBackground;
            internal Vector4 outputTexelSize;
        }

        internal ScreenSpacePass(Material material, ComputeShader tileShader)
        {
            this.material = material;
            if (tileShader != null) screenTiles = new ApicScreenSpaceTiles(tileShader);
        }

        internal void Dispose()
        {
            // 密集度テクスチャ本体はSimulationTexturesが所有する。参照用のハンドルだけを解放する。
            surfaceDensityHandle?.Release();
            surfaceDensityHandle = null;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            OceanSurfaceRenderer surface = OceanSurfaceRenderer.ActiveScreenSpace;
            if (surface == null || !surface.HasScreenSpaceParticles) return;
            SimulationState state = surface.State;
            if (state.buffers.apicParticle == null || state.buffers.activeParticleList == null ||
                state.buffers.particleDrawArgs == null)
                return;

            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            if (resources.isActiveTargetBackBuffer || !resources.activeDepthTexture.IsValid()) return;
            UniversalCameraData camera = frameData.Get<UniversalCameraData>();
            int width = Mathf.Max(1, camera.cameraTargetDescriptor.width / 2);
            int height = Mathf.Max(1, camera.cameraTargetDescriptor.height / 2);

            BindSurface(state, surface, width, height);

            if (surfaceDensityHandle == null || surfaceDensityHandle.rt != state.textures.apicSurfaceDensity)
            {
                surfaceDensityHandle?.Release();
                surfaceDensityHandle = RTHandles.Alloc(state.textures.apicSurfaceDensity, transferOwnership: false);
            }
            TextureHandle surfaceDensity = renderGraph.ImportTexture(surfaceDensityHandle);

            var depthDesc = new TextureDesc(width, height)
            {
                colorFormat = GraphicsFormat.R32G32B32A32_SFloat,
                filterMode = FilterMode.Bilinear,
                clearBuffer = true,
                clearColor = Color.clear,
                name = "APIC SSFR depth, coverage, density and radius"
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
                data.args = state.buffers.particleDrawArgs;
                data.shaderPass = 0;
                builder.UseTexture(surfaceDensity);
                builder.SetRenderAttachment(particleDepth, 0);
                builder.SetRenderAttachmentDepth(nearest);
                builder.AllowGlobalStateModification(true);
                builder.SetGlobalTextureAfterPass(particleDepth, ParticleDepthId);
                builder.SetRenderFunc((ParticleData d, RasterGraphContext context) =>
                    context.cmd.DrawProceduralIndirect(Matrix4x4.identity, d.material, d.shaderPass,
                        MeshTopology.Triangles, d.args));
            }

            using (var builder = renderGraph.AddRasterRenderPass<ParticleData>("APIC SSFR particle thickness", out var data))
            {
                data.material = material;
                data.args = state.buffers.particleDrawArgs;
                data.shaderPass = 1;
                builder.UseTexture(surfaceDensity);
                builder.SetRenderAttachment(thickness, 0);
                builder.AllowGlobalStateModification(true);
                builder.SetGlobalTextureAfterPass(thickness, ThicknessId);
                builder.SetRenderFunc((ParticleData d, RasterGraphContext context) =>
                    context.cmd.DrawProceduralIndirect(Matrix4x4.identity, d.material, d.shaderPass,
                        MeshTopology.Triangles, d.args));
            }

            var filteredDesc = new TextureDesc(width, height)
            {
                colorFormat = GraphicsFormat.R32G32B32A32_SFloat,
                filterMode = FilterMode.Bilinear,
                // 未描画タイルも、次のブラーや輪郭の補間から参照される。
                clearBuffer = true,
                clearColor = Color.clear,
                name = "APIC SSFR horizontal blur"
            };
            TextureHandle horizontal = renderGraph.CreateTexture(filteredDesc);
            filteredDesc.name = "APIC SSFR vertical blur";
            TextureHandle smoothed = renderGraph.CreateTexture(filteredDesc);
            // 画面の配列化や動的解像度では従来の全画面パスを使用する。
            bool tiled = screenTiles != null && camera.cameraTargetDescriptor.dimension == TextureDimension.Tex2D
                && !camera.cameraTargetDescriptor.useDynamicScale;
            var work = tiled ? screenTiles.Build(renderGraph, particleDepth, width, height) : default;
            AddBlit(renderGraph, "APIC SSFR horizontal blur", particleDepth, horizontal, 2, work, 0, thickness);
            AddBlit(renderGraph, "APIC SSFR vertical blur", horizontal, smoothed, 3, work, DepthId);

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
                data.sceneDepth = resources.activeDepthTexture;
                data.shaderPass = 4;
                data.work = work;
                data.copyBackground = work.IsValid;
                data.outputTexelSize = new Vector4(1f / camera.cameraTargetDescriptor.width,
                    1f / camera.cameraTargetDescriptor.height, 0, 0);
                builder.UseTexture(cameraColor);
                builder.UseTexture(smoothed);
                builder.UseTexture(particleDepth);
                builder.UseTexture(thickness);
                builder.UseTexture(data.sceneDepth);
                UseTiles(builder, work);
                builder.SetRenderAttachment(composite, 0);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc((BlitData d, RasterGraphContext context) =>
                {
                    context.cmd.SetGlobalTexture(SceneDepthId, d.sceneDepth,
                        RenderTextureSubElement.Depth);
                    DrawSurface(d, context);
                });
            }
            resources.cameraColor = composite;

        }

        private void AddBlit(RenderGraph graph, string name, TextureHandle source,
            TextureHandle destination, int shaderPass, ApicScreenSpaceTiles.Work work, int globalId = 0,
            TextureHandle additionalSource = default)
        {
            using var builder = graph.AddRasterRenderPass<BlitData>(name, out var data);
            data.material = material;
            data.source = source;
            data.shaderPass = shaderPass;
            data.work = work;
            var size = graph.GetTextureDesc(destination);
            data.outputTexelSize = new Vector4(1f / size.width, 1f / size.height, 0, 0);
            builder.UseTexture(source);
            UseTiles(builder, work);
            if (additionalSource.IsValid()) builder.UseTexture(additionalSource);
            builder.SetRenderAttachment(destination, 0);
            if (globalId != 0)
            {
                builder.SetGlobalTextureAfterPass(destination, globalId);
            }
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc((BlitData d, RasterGraphContext context) => DrawSurface(d, context));
        }

        private static void UseTiles(IRasterRenderGraphBuilder builder, ApicScreenSpaceTiles.Work work)
        {
            if (!work.IsValid) return;
            builder.UseTexture(work.tiles);
            builder.UseTexture(work.mask);
            builder.UseBuffer(work.arguments);
        }

        private static void DrawSurface(BlitData data, RasterGraphContext context)
        {
            var cmd = context.cmd;
            cmd.SetGlobalFloat("_SSFRUseTiles", data.work.IsValid ? 1f : 0f);
            cmd.SetGlobalVector("_SSFROutputTexelSize", data.work.IsValid ? data.outputTexelSize : Vector4.zero);
            if (!data.work.IsValid)
            {
                Blitter.BlitTexture(cmd, data.source, new Vector4(1, 1, 0, 0), data.material, data.shaderPass);
                return;
            }
            cmd.SetGlobalTexture("_BlitTexture", data.source);
            cmd.SetGlobalTexture("_SSFRScreenTiles", data.work.tiles);
            // 対象外の画素にだけ背景をコピーし、活動タイルへの二重書き込みを避ける。
            // 屈折は書き込み先と別の元画像から読む。
            if (data.copyBackground)
            {
                cmd.SetGlobalTexture("_SSFRScreenTileMask", data.work.mask);
                cmd.DrawProcedural(Matrix4x4.identity, data.material, 5, MeshTopology.Triangles, 3);
            }
            cmd.DrawProceduralIndirect(Matrix4x4.identity, data.material, data.shaderPass,
                MeshTopology.Triangles, data.work.arguments);
        }

        private void BindSurface(SimulationState state, OceanSurfaceRenderer surface, int width, int height)
        {
            material.SetBuffer("_ApicParticle", state.buffers.apicParticle);
            material.SetBuffer("_ActiveParticleListRead", state.buffers.activeParticleList);
            material.SetTexture("_ApicSurfaceDensityRead", state.textures.apicSurfaceDensity);
            material.SetInt("_ApicSurfaceDensityWidth", state.textures.apicSurfaceDensity.width);
            material.SetFloat("_SSFRParticleRadius", state.settings.Surface.ParticleRadius);
            material.SetFloat("_SSFRBlurRadius", state.settings.Surface.ScreenSpaceBlurRadius);
            material.SetFloat("_SSFRDepthEdgeScale", Mathf.Max(state.settings.Surface.ParticleRadius * 2f,
                state.dxApic * 0.75f));
            material.SetFloat("_SSFROpacity", surface.SurfaceMaterial != null &&
                surface.SurfaceMaterial.HasProperty("_SSFROpacity")
                ? surface.SurfaceMaterial.GetFloat("_SSFROpacity") : 0.85f);
            material.SetVector("_SSFRInvSize", new Vector4(1f / width, 1f / height, width, height));

            Material ocean = surface.OceanMaterial;
            Material foam = surface.SurfaceMaterial;
            if (ocean != null)
            {
                material.SetColor("_WaterColor", ocean.GetColor("_WaterColor"));
                material.SetColor("_AbsorptionColor", ocean.GetColor("_AbsorptionColor"));
                material.SetFloat("_Density", Mathf.Max(ocean.GetFloat("_Density"), 0f));
            }
            if (foam != null)
            {
                material.SetColor("_FoamColor", foam.GetColor("_FoamColor"));
                material.SetFloat("_FoamBrightness", foam.GetFloat("_FoamBrightness"));
                material.SetFloat("_SSFRSprayRadiusScale", foam.GetFloat("_SSFRSprayRadiusScale"));
                material.SetFloat("_SSFRDensityThreshold", foam.GetFloat("_SSFRDensityThreshold"));
                material.SetFloat("_FoamNoiseScale", foam.GetFloat("_FoamNoiseScale"));
                material.SetFloat("_FoamNoiseStrength", foam.GetFloat("_FoamNoiseStrength"));
                material.SetFloat("_FoamInteriorContrast", foam.GetFloat("_FoamInteriorContrast"));
                material.SetFloat("_ApicFoamIntensity", foam.GetFloat("_ApicFoamIntensity"));
                material.SetFloat("_ReflectionStrength", foam.GetFloat("_ReflectionStrength"));
                material.SetFloat("_SSFRCoreTransmission", foam.GetFloat("_SSFRCoreTransmission"));
                material.SetFloat("_SSFRCoreThickness", foam.GetFloat("_SSFRCoreThickness"));
                material.SetFloat("_SSFRRefractionStrength", foam.HasProperty("_SSFRRefractionStrength")
                    ? foam.GetFloat("_SSFRRefractionStrength") : 1f);
                material.SetFloat("_SkyReflectionRotation", foam.GetFloat("_SkyReflectionRotation"));
                material.SetTexture("_SkyReflectionTex", foam.GetTexture("_SkyReflectionTex"));
            }
        }
    }
}
