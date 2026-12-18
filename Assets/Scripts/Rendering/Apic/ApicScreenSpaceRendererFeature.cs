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
    private OpaqueInputPass opaqueInputs;
    private TransparentTimingPass transparentBegin, transparentEnd;

    public override void Create()
    {
        transparentBegin = new TransparentTimingPass(true);
        transparentEnd = new TransparentTimingPass(false);
        pass?.Dispose();
        pass = null;
        opaqueInputs = null;
        CoreUtils.Destroy(material);
        material = null;
        if (screenSpaceShader == null)
            screenSpaceShader = Shader.Find("Hidden/CoupledFluid/ApicScreenSpace");
        if (screenSpaceShader == null) return;

        material = CoreUtils.CreateEngineMaterial(screenSpaceShader);
        opaqueInputs = new OpaqueInputPass();
        pass = new ScreenSpacePass(material, screenTileShader)
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing
        };
        pass.ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Color);
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        var surface = OceanSurfaceRenderer.ActiveScreenSpace;
        if (surface == null || renderingData.cameraData.cameraType != CameraType.Game) return;
        // 通常のメッシュ描画はURPへ任せたまま、その透明描画区間を囲む。
        // APIC粒子がゼロでもSWE・FFTの時間を記録する。
        if (surface.State.gpuTimings.Enabled)
        {
            renderer.EnqueuePass(transparentBegin);
            renderer.EnqueuePass(transparentEnd);
        }
        if (pass == null || !surface.HasScreenSpaceParticles) return;
        renderer.EnqueuePass(opaqueInputs);
        renderer.EnqueuePass(pass);
    }

    private sealed class TransparentTimingPass : ScriptableRenderPass
    {
        private readonly bool begin;
        internal TransparentTimingPass(bool begin)
        {
            this.begin = begin;
            renderPassEvent = begin
                ? (RenderPassEvent)((int)RenderPassEvent.BeforeRenderingTransparents - 1)
                : RenderPassEvent.AfterRenderingTransparents;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var timings = OceanSurfaceRenderer.ActiveScreenSpace?.State.gpuTimings;
            var sampler = timings?.GetSampler(SimulationGpuTimings.Stage.Transparents);
            if (begin) graph.BeginProfilingSampler(sampler);
            else graph.EndProfilingSampler(sampler);
        }
    }

    protected override void Dispose(bool disposing)
    {
        pass?.Dispose();
        CoreUtils.Destroy(material);
        material = null;
        pass = null;
        opaqueInputs = null;
    }

    // 背景色と深度をSWE描画前に用意させる。コピーはURPの既存処理が行い、このパス自体は描画しない。
    private sealed class OpaqueInputPass : ScriptableRenderPass
    {
        internal OpaqueInputPass()
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Color);
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData) { }
    }

    private sealed class ScreenSpacePass : ScriptableRenderPass
    {
        private static readonly int DepthId = Shader.PropertyToID("_SSFRFilteredDepth");
        private static readonly int ParticleDepthId = Shader.PropertyToID("_SSFRParticleDepth");
        private static readonly int ThicknessId = Shader.PropertyToID("_SSFRThickness");
        private static readonly int BackDepthId = Shader.PropertyToID("_SSFRBackDepth");
        private static readonly int FilteredBackDepthId = Shader.PropertyToID("_SSFRFilteredBackDepth");
        private static readonly int VisibleParticleListId = Shader.PropertyToID("_VisibleParticleList");
        private static readonly int SceneDepthId = Shader.PropertyToID("_SSFRSceneDepth");
        private readonly Material material;
        private readonly ApicScreenSpaceTiles screenTiles;
        private readonly ApicScreenSpaceParticles screenParticles = new();
        private RTHandle surfaceDensityHandle;
        private RTHandle sweOpticsHandle, sweStateHandle;

        private sealed class ParticleData
        {
            internal Material material;
            internal BufferHandle args, particles;
            internal int argsOffset;
            internal int shaderPass;
            internal TextureHandle sceneDepth;
            internal Vector4 outputTexelSize;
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
            sweOpticsHandle?.Release();
            sweOpticsHandle = null;
            sweStateHandle?.Release();
            sweStateHandle = null;
        }

        private static TextureHandle ImportTexture(RenderGraph graph, RenderTexture texture, ref RTHandle handle)
        {
            if (handle == null || handle.rt != texture)
            {
                handle?.Release();
                handle = RTHandles.Alloc(texture, transferOwnership: false);
            }
            return graph.ImportTexture(handle);
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            OceanSurfaceRenderer surface = OceanSurfaceRenderer.ActiveScreenSpace;
            if (surface == null || !surface.HasScreenSpaceParticles) return;
            SimulationState state = surface.State;
            if (state.buffers.apicParticle == null || state.buffers.activeParticleList == null ||
                state.buffers.activeParticleCount == null)
                return;

            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            if (resources.isActiveTargetBackBuffer || !resources.activeDepthTexture.IsValid() ||
                !resources.cameraOpaqueTexture.IsValid() || !resources.cameraDepthTexture.IsValid()) return;
            UniversalCameraData camera = frameData.Get<UniversalCameraData>();
            // 半解像度でも最低1画素を確保し、テクスチャ作成と逆解像度の計算を成立させる。
            int width = Mathf.Max(1, camera.cameraTargetDescriptor.width / 2);
            int height = Mathf.Max(1, camera.cameraTargetDescriptor.height / 2);

            BindSurface(state, surface, width, height);

            TextureHandle surfaceDensity = ImportTexture(renderGraph, state.textures.apicSurfaceDensity, ref surfaceDensityHandle);
            TextureHandle sweOptics = ImportTexture(renderGraph, state.textures.sweOptics, ref sweOpticsHandle);
            TextureHandle sweState = ImportTexture(renderGraph, state.textures.sweStateRead, ref sweStateHandle);
            var particles = screenParticles.Build(renderGraph, state, material, surfaceDensity, camera);

            var depthDesc = new TextureDesc(width, height)
            {
                colorFormat = GraphicsFormat.R32G32_SFloat,
                filterMode = FilterMode.Bilinear,
                clearBuffer = true,
                clearColor = Color.clear,
                name = "APIC SSFR liquid depth and coverage"
            };
            var thicknessDesc = new TextureDesc(width, height)
            {
                colorFormat = GraphicsFormat.R16G16_SFloat,
                filterMode = FilterMode.Bilinear,
                clearBuffer = true,
                clearColor = Color.clear,
                name = "APIC SSFR visual and optical thickness"
            };
            var zDesc = new TextureDesc(width, height)
            {
                depthBufferBits = DepthBits.Depth24,
                clearBuffer = true,
                name = "APIC SSFR nearest particle"
            };
            TextureHandle particleDepth = renderGraph.CreateTexture(depthDesc);
            TextureHandle thickness = renderGraph.CreateTexture(thicknessDesc);
            var backDesc = new TextureDesc(width, height)
            {
                colorFormat = GraphicsFormat.R32_SFloat,
                filterMode = FilterMode.Bilinear,
                clearBuffer = true,
                clearColor = Color.clear,
                name = "APIC SSFR farthest back surface"
            };
            TextureHandle backDepth = renderGraph.CreateTexture(backDesc);
            TextureHandle nearest = renderGraph.CreateTexture(zDesc);

            using (var builder = renderGraph.AddRasterRenderPass<ParticleData>("APIC SSFR particle depth", out var data,
                state.gpuTimings.GetSampler(SimulationGpuTimings.Stage.SsfrParticles)))
            {
                data.material = material;
                UseParticles(builder, data, particles, false);
                data.shaderPass = 0;
                builder.UseTexture(surfaceDensity);
                builder.SetRenderAttachment(particleDepth, 0);
                builder.SetRenderAttachmentDepth(nearest);
                builder.AllowGlobalStateModification(true);
                builder.SetGlobalTextureAfterPass(particleDepth, ParticleDepthId);
                builder.SetRenderFunc((ParticleData d, RasterGraphContext context) =>
                    DrawParticles(d, context));
            }

            using (var builder = renderGraph.AddRasterRenderPass<ParticleData>("APIC SSFR particle thickness", out var data,
                state.gpuTimings.GetSampler(SimulationGpuTimings.Stage.SsfrParticles)))
            {
                data.material = material;
                UseParticles(builder, data, particles, false);
                data.shaderPass = 1;
                data.sceneDepth = resources.activeDepthTexture;
                builder.UseTexture(surfaceDensity);
                builder.UseTexture(data.sceneDepth);
                builder.SetRenderAttachment(thickness, 0);
                // 厚みの加算と同じ描画で、裏面はMaxブレンドで取得する。
                builder.SetRenderAttachment(backDepth, 1);
                builder.SetGlobalTextureAfterPass(backDepth, BackDepthId);
                builder.AllowGlobalStateModification(true);
                builder.SetGlobalTextureAfterPass(thickness, ThicknessId);
                builder.SetRenderFunc((ParticleData d, RasterGraphContext context) =>
                {
                    context.cmd.SetGlobalTexture(SceneDepthId, d.sceneDepth, RenderTextureSubElement.Depth);
                    DrawParticles(d, context);
                });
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
            var filteredBackDesc = new TextureDesc(width, height)
            {
                // 光学厚さはRGBA側のAへ格納し、ここには裏面深度だけを保持する。
                colorFormat = GraphicsFormat.R32_SFloat,
                filterMode = FilterMode.Bilinear,
                clearBuffer = true,
                clearColor = Color.clear,
                name = "APIC SSFR horizontal back depth"
            };
            TextureHandle horizontalBack = renderGraph.CreateTexture(filteredBackDesc);
            filteredBackDesc.name = "APIC SSFR filtered back depth";
            TextureHandle smoothedBack = renderGraph.CreateTexture(filteredBackDesc);
            // 画面の配列化や動的解像度では従来の全画面パスを使用する。
            bool tiled = screenTiles != null && camera.cameraTargetDescriptor.dimension == TextureDimension.Tex2D
                && !camera.cameraTargetDescriptor.useDynamicScale;
            var tileSampler = state.gpuTimings.GetSampler(SimulationGpuTimings.Stage.SsfrTiles);
            var filterSampler = state.gpuTimings.GetSampler(SimulationGpuTimings.Stage.SsfrFilter);
            var work = tiled ? screenTiles.Build(renderGraph, particleDepth, width, height, tileSampler) : default;
            AddBlit(renderGraph, "APIC SSFR horizontal blur", particleDepth, horizontal, 2, work,
                filterSampler, 0, thickness, horizontalBack, backDepth);
            AddBlit(renderGraph, "APIC SSFR vertical blur", horizontal, smoothed, 3, work,
                filterSampler, DepthId, horizontalBack, smoothedBack);

            TextureHandle cameraColor = resources.activeColorTexture;
            var colorDesc = renderGraph.GetTextureDesc(cameraColor);
            colorDesc.name = "Camera color with APIC SSFR";
            colorDesc.clearBuffer = false;
            colorDesc.depthBufferBits = DepthBits.None;
            colorDesc.msaaSamples = MSAASamples.None;
            TextureHandle composite = renderGraph.CreateTexture(colorDesc);

            using (var builder = renderGraph.AddRasterRenderPass<BlitData>("APIC SSFR composite", out var data,
                state.gpuTimings.GetSampler(SimulationGpuTimings.Stage.SsfrComposite)))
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
                // 通常の背景はSWE描画後の画面、屈折の参照元はSWE描画前の不透明物。
                builder.UseTexture(resources.cameraOpaqueTexture);
                builder.UseTexture(resources.cameraDepthTexture);
                builder.UseTexture(sweOptics);
                builder.UseTexture(sweState);
                builder.UseTexture(smoothed);
                builder.UseTexture(particleDepth);
                builder.UseTexture(thickness);
                builder.UseTexture(smoothedBack);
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

            var foamDesc = new TextureDesc(width, height)
            {
                // R: 泡密度、G: 密度で重み付けした深度。色の画像はぼかさない。
                colorFormat = GraphicsFormat.R32G32_SFloat,
                filterMode = FilterMode.Bilinear,
                clearBuffer = true,
                clearColor = Color.clear,
                name = "APIC SSFR foam density"
            };
            TextureHandle foamField = renderGraph.CreateTexture(foamDesc);
            // 低密集度の粒子だけを、密集度に応じた範囲へ滑らかに重ねる。
            using (var builder = renderGraph.AddRasterRenderPass<ParticleData>("APIC SSFR foam density", out var data,
                state.gpuTimings.GetSampler(SimulationGpuTimings.Stage.SsfrFoam)))
            {
                data.material = material;
                UseParticles(builder, data, particles, true);
                data.shaderPass = 6;
                data.sceneDepth = resources.activeDepthTexture;
                data.outputTexelSize = new Vector4(1f / width, 1f / height, 0, 0);
                builder.UseTexture(surfaceDensity);
                builder.UseTexture(smoothed);
                builder.UseTexture(data.sceneDepth);
                builder.SetRenderAttachment(foamField, 0);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc((ParticleData d, RasterGraphContext context) =>
                {
                    context.cmd.SetGlobalTexture(SceneDepthId, d.sceneDepth, RenderTextureSubElement.Depth);
                    context.cmd.SetGlobalVector("_SSFROutputTexelSize", d.outputTexelSize);
                    DrawParticles(d, context);
                });
            }

            // 泡だけの領域も描画する。水面用の活動タイルとは別に、泡密度のある範囲を求める。
            var foamWork = tiled ? screenTiles.Build(renderGraph, foamField, width, height, tileSampler) : default;
            using (var builder = renderGraph.AddRasterRenderPass<BlitData>("APIC SSFR foam composite", out var data,
                state.gpuTimings.GetSampler(SimulationGpuTimings.Stage.SsfrFoam)))
            {
                data.material = material;
                data.source = foamField;
                data.sceneDepth = resources.activeDepthTexture;
                data.shaderPass = 7;
                data.work = foamWork;
                data.outputTexelSize = new Vector4(1f / camera.cameraTargetDescriptor.width,
                    1f / camera.cameraTargetDescriptor.height, 0, 0);
                builder.UseTexture(foamField);
                builder.UseTexture(smoothed);
                builder.UseTexture(data.sceneDepth);
                UseTiles(builder, foamWork);
                builder.SetRenderAttachment(composite, 0, AccessFlags.ReadWrite);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc((BlitData d, RasterGraphContext context) =>
                {
                    context.cmd.SetGlobalTexture(SceneDepthId, d.sceneDepth, RenderTextureSubElement.Depth);
                    DrawSurface(d, context);
                });
            }
            resources.cameraColor = composite;

        }

        private void AddBlit(RenderGraph graph, string name, TextureHandle source,
            TextureHandle destination, int shaderPass, ApicScreenSpaceTiles.Work work, ProfilingSampler sampler, int globalId = 0,
            TextureHandle additionalSource = default, TextureHandle filteredBackTarget = default,
            TextureHandle backSource = default)
        {
            using var builder = graph.AddRasterRenderPass<BlitData>(name, out var data, sampler);
            data.material = material;
            data.source = source;
            data.shaderPass = shaderPass;
            data.work = work;
            data.copyBackground = false;
            var size = graph.GetTextureDesc(destination);
            data.outputTexelSize = new Vector4(1f / size.width, 1f / size.height, 0, 0);
            builder.UseTexture(source);
            UseTiles(builder, work);
            if (additionalSource.IsValid()) builder.UseTexture(additionalSource);
            if (backSource.IsValid()) builder.UseTexture(backSource);
            builder.SetRenderAttachment(destination, 0);
            if (filteredBackTarget.IsValid())
            {
                // 深度・光学厚さと同じパスで裏面を平滑化し、描画パスは増やさない。
                builder.SetRenderAttachment(filteredBackTarget, 1);
                builder.SetGlobalTextureAfterPass(filteredBackTarget, FilteredBackDepthId);
            }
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

        private static void UseParticles(IRasterRenderGraphBuilder builder, ParticleData data,
            ApicScreenSpaceParticles.Work work, bool foam)
        {
            data.particles = foam ? work.foam : work.liquid;
            data.args = work.arguments;
            data.argsOffset = foam ? 4 * sizeof(uint) : 0;
            builder.UseBuffer(data.particles);
            builder.UseBuffer(data.args);
        }

        private static void DrawParticles(ParticleData data, RasterGraphContext context)
        {
            context.cmd.SetGlobalBuffer(VisibleParticleListId, data.particles);
            context.cmd.DrawProceduralIndirect(Matrix4x4.identity, data.material, data.shaderPass,
                MeshTopology.Triangles, data.args, data.argsOffset);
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
            OceanSurfaceRenderer.BindEnvironment(material);
            material.SetBuffer("_ApicParticle", state.buffers.apicParticle);
            material.SetTexture("_ApicSurfaceDensityRead", state.textures.apicSurfaceDensity);
            material.SetInt("_ApicSurfaceDensityWidth", state.textures.apicSurfaceDensity.width);
            // 描画半径の下限はここで一度だけ適用する。各パスで同じ半径を使う。
            material.SetFloat("_SSFRParticleRadius", Mathf.Max(state.settings.Surface.ParticleRadius, 0.001f));
            material.SetFloat("_SSFRBlurRadius", state.settings.Surface.ScreenSpaceBlurRadius);
            // 深度差の重みが極端に鋭くならない最小幅。シェーダー側での再制限は不要。
            material.SetFloat("_SSFRDepthEdgeScale", Mathf.Max(0.01f,
                Mathf.Max(state.settings.Surface.ParticleRadius * 2f, state.dxApic * 0.75f)));
            material.SetFloat("_SSFROpacity", surface.SurfaceMaterial != null &&
                surface.SurfaceMaterial.HasProperty("_SSFROpacity")
                ? surface.SurfaceMaterial.GetFloat("_SSFROpacity") : 0.85f);
            material.SetVector("_SSFRInvSize", new Vector4(1f / width, 1f / height, width, height));

            Material ocean = surface.OceanMaterial;
            Material foam = surface.SurfaceMaterial;
            if (ocean != null)
            {
                surface.BindWaterOptics(material);
                material.SetFloat("_ReflectionStrength", ocean.GetFloat("_ReflectionStrength"));
                Texture reflectionSky = ocean.GetTexture("_SkyReflectionTex");
                material.SetTexture("_SkyReflectionTex", reflectionSky);
                if (reflectionSky != null)
                    material.SetVector("_SkyReflectionTex_TexelSize", new Vector4(1f / reflectionSky.width,
                        1f / reflectionSky.height, reflectionSky.width, reflectionSky.height));
                BindCaustics(state, ocean);
            }
            if (foam != null)
            {
                material.SetColor("_FoamColor", foam.GetColor("_FoamColor"));
                material.SetFloat("_FoamBrightness", foam.GetFloat("_FoamBrightness"));
                material.SetFloat("_SSFRSprayRadiusScale", foam.GetFloat("_SSFRSprayRadiusScale"));
                material.SetFloat("_SSFRFoamConnectionScale", foam.GetFloat("_SSFRFoamConnectionScale"));
                material.SetFloat("_SSFRDensityThreshold", foam.GetFloat("_SSFRDensityThreshold"));
                material.SetFloat("_SSFRFoamLightingStrength", foam.GetFloat("_SSFRFoamLightingStrength"));
                material.SetFloat("_ApicFoamIntensity", foam.GetFloat("_ApicFoamIntensity"));
                material.SetFloat("_SSFRReflectionScale", foam.GetFloat("_SSFRReflectionScale"));
                material.SetColor("_SSFRReflectionColor", foam.GetColor("_SSFRReflectionColor"));
                material.SetFloat("_SSFRSweFullAngle", foam.GetFloat("_SSFRSweFullAngle"));
                material.SetFloat("_SSFRSweZeroAngle", foam.GetFloat("_SSFRSweZeroAngle"));
                material.SetFloat("_SSFRSeamBlendWidth", foam.GetFloat("_SSFRSeamBlendWidth"));
            }
        }

        private void BindCaustics(SimulationState state, Material ocean)
        {
            material.SetTexture("_SweStateRead", state.textures.sweStateRead);
            material.SetTexture("_SweOptics", state.textures.sweOptics);
            material.SetVector("_SweOpticsDomain", new Vector4(state.worldOffset.x, state.worldOffset.y,
                state.sweGridRes.x * state.dxSwe, state.sweGridRes.y * state.dxSwe));
            material.SetFloat("_SweOpticsCellSize", state.dxSwe);
            material.SetFloat("_SweFftBlendWidth", ocean.GetFloat("_SweFftBlendWidth"));
            material.SetFloat("_FoamIntensity", ocean.GetFloat("_FoamIntensity"));
            material.SetTexture("_CausticsTexture", ocean.GetTexture("_CausticsTexture"));
            material.SetFloat("_CausticsIntensity", ocean.GetFloat("_CausticsIntensity"));
            material.SetFloat("_CausticsTexSize", ocean.GetFloat("_CausticsTexSize"));
            material.SetFloat("_CausticsDistortion", ocean.GetFloat("_CausticsDistortion"));
            material.SetFloat("_CausticsFocusDepth", ocean.GetFloat("_CausticsFocusDepth"));
            material.SetFloat("_CausticsWaveFocus", ocean.GetFloat("_CausticsWaveFocus"));
            material.SetFloat("_CausticsFoamShadow", ocean.GetFloat("_CausticsFoamShadow"));
            material.SetFloat("_CausticsAttenuation", ocean.GetFloat("_CausticsAttenuation"));
        }
    }
}
