using System;
using UnityEngine;
namespace FluidSimulation
{
    public sealed class FftOceanSimulation : IOceanWaveField, IDisposable
    {
        private readonly FftOceanSettings settings;
        private readonly ComputeShader fftShader;
        private bool disposed;
        private float simulationTime;
        public bool IsReady => !disposed && displacementMaps != null;
        public Texture GetDisplacement(int cascade) => displacementMaps[cascade];
        public float GetDomainSize(int cascade) => settings.domainSizes[cascade];
        private RenderTexture[] h0Textures;
        private RenderTexture[] spectrumH, spectrumDx, spectrumDz;
        private RenderTexture[] pingPongH, pingPongDx, pingPongDz;
        private RenderTexture[] displacementMaps;


        private Texture2D butterflyTexture;
        private int stages;

        private int kernelInit, kernelUpdate;
        private int kernelIFFTHorizontal, kernelIFFTVertical, kernelFinalize;

        public FftOceanSimulation(FftOceanSettings settings, ComputeShader shader)
        {
            settings.Validate();
            this.settings = settings.Copy();
            if (shader == null) throw new ArgumentException("FFT compute shader is required.");
            try
            {
                fftShader = UnityEngine.Object.Instantiate(shader);
                stages = (int)Mathf.Log(settings.resolution, 2);
                CacheKernels();
                InitializeTextures();
                CreateButterflyTexture();
                GenerateInitialSpectrum();
                Tick(0);
            }
            catch { Dispose(); throw; }
        }

        private void CacheKernels()
        {
            kernelInit = RequiredKernel.Find(fftShader, "InitJonswap");
            kernelUpdate = RequiredKernel.Find(fftShader, "UpdateTimeSpectrum");
            kernelIFFTHorizontal = RequiredKernel.Find(fftShader, "IFFT_Horizontal");
            kernelIFFTVertical = RequiredKernel.Find(fftShader, "IFFT_Vertical");
            kernelFinalize = RequiredKernel.Find(fftShader, "IFFT_Finalize");
        }

        public void Tick(float time)
        {
            if (disposed) throw new ObjectDisposedException(nameof(FftOceanSimulation));
            simulationTime = time;
            for (int i = 0; i < settings.lodCount; i++)
            {
                UpdateTimeDependentSpectrum(i);
                RunIFFT(i);
            }
        }

        void InitializeTextures()
        {
            h0Textures = new RenderTexture[settings.lodCount];
            spectrumH = new RenderTexture[settings.lodCount];
            spectrumDx = new RenderTexture[settings.lodCount];
            spectrumDz = new RenderTexture[settings.lodCount];
            pingPongH = new RenderTexture[settings.lodCount];
            pingPongDx = new RenderTexture[settings.lodCount];
            pingPongDz = new RenderTexture[settings.lodCount];
            displacementMaps = new RenderTexture[settings.lodCount];

            for (int i = 0; i < settings.lodCount; i++)
            {
                h0Textures[i] = CreateRenderTexture(settings.resolution, RenderTextureFormat.ARGBFloat);
                spectrumH[i] = CreateRenderTexture(settings.resolution, RenderTextureFormat.RGFloat);
                spectrumDx[i] = CreateRenderTexture(settings.resolution, RenderTextureFormat.RGFloat);
                spectrumDz[i] = CreateRenderTexture(settings.resolution, RenderTextureFormat.RGFloat);
                pingPongH[i] = CreateRenderTexture(settings.resolution, RenderTextureFormat.RGFloat);
                pingPongDx[i] = CreateRenderTexture(settings.resolution, RenderTextureFormat.RGFloat);
                pingPongDz[i] = CreateRenderTexture(settings.resolution, RenderTextureFormat.RGFloat);
                displacementMaps[i] = CreateRenderTexture(settings.resolution, RenderTextureFormat.ARGBFloat);
            }


        }

        RenderTexture CreateRenderTexture(int size, RenderTextureFormat format)
        {
            RenderTexture rt = new RenderTexture(size, size, 0, format);
            rt.enableRandomWrite = true;
            rt.wrapMode = TextureWrapMode.Repeat;
            if (!rt.Create())
            {
                UnityEngine.Object.Destroy(rt);
                throw new InvalidOperationException("Could not create FFT render texture.");
            }
            return rt;
        }

        // バタフライ演算用テクスチャの生成
        void CreateButterflyTexture()
        {
            butterflyTexture = new Texture2D(stages, settings.resolution, TextureFormat.RGBAFloat, false, true);
            Color[] colors = new Color[settings.resolution * stages];

            for (int i = 0; i < settings.resolution; i++)
            {
                for (int stage = 0; stage < stages; stage++)
                {
                    int butterflyWidth = 2 << stage;
                    int halfWidth = butterflyWidth >> 1;
                    int k = i % butterflyWidth;
                    bool isTop = k < halfWidth;

                    // 回転子 e^(-i * 2PI * k / N)
                    float angle = 2.0f * Mathf.PI * (k % halfWidth) / butterflyWidth;
                    float twiddleRe = Mathf.Cos(angle);
                    float twiddleIm = Mathf.Sin(angle);

                    if (!isTop)
                    {
                        twiddleRe = -twiddleRe;
                        twiddleIm = -twiddleIm;
                    }

                    int topIdx = isTop ? i : i - halfWidth;
                    int botIdx = isTop ? i + halfWidth : i;

                    if (stage == 0)
                    {
                        topIdx = ReverseBits(topIdx, stages);
                        botIdx = ReverseBits(botIdx, stages);
                    }

                    int pixelIndex = stage + i * stages;
                    colors[pixelIndex] = new Color(twiddleRe, twiddleIm, topIdx, botIdx);
                }
            }
            butterflyTexture.SetPixels(colors);
            butterflyTexture.Apply();
        }

        int ReverseBits(int index, int bits)
        {
            int rev = 0;
            for (int i = 0; i < bits; i++)
            {
                rev = (rev << 1) | ((index >> i) & 1);
            }
            return rev;
        }

        void GenerateInitialSpectrum()
        {
            for (int i = 0; i < settings.lodCount; i++)
            {
                fftShader.SetTexture(kernelInit, "H0_Texture", h0Textures[i]);
                fftShader.SetInt("N", settings.resolution);
                fftShader.SetFloat("Length", settings.domainSizes[i]);
                fftShader.SetFloat("Gravity", 9.81f);
                fftShader.SetFloat("WindSpeed", settings.windSpeed);
                fftShader.SetFloat("WindDirection", settings.windDirection * Mathf.Deg2Rad);
                fftShader.SetFloat("Fetch", settings.fetch);
                fftShader.SetFloat("PeakEnhancement", settings.peakEnhancement);
                fftShader.SetFloat("SpreadStrength", settings.spreadStrength);

                Dispatch(fftShader, kernelInit);
            }
        }

        void UpdateTimeDependentSpectrum(int lodIndex)
        {
            fftShader.SetTexture(kernelUpdate, "H0_Texture", h0Textures[lodIndex]);
            fftShader.SetTexture(kernelUpdate, "OutH_Spectrum", spectrumH[lodIndex]);
            fftShader.SetTexture(kernelUpdate, "OutDx_Spectrum", spectrumDx[lodIndex]);
            fftShader.SetTexture(kernelUpdate, "OutDz_Spectrum", spectrumDz[lodIndex]);

            fftShader.SetInt("N", settings.resolution);
            fftShader.SetFloat("Length", settings.domainSizes[lodIndex]);
            fftShader.SetFloat("Gravity", 9.81f);
            fftShader.SetFloat("Time", simulationTime);

            Dispatch(fftShader, kernelUpdate);
        }

        // =========================================================
        // IFFT (逆高速フーリエ変換) の実行
        // =========================================================
        void RunIFFT(int lodIndex)
        {
            bool pingPong = true;

            for (int i = 0; i < stages; i++)
            {
                fftShader.SetInt("Stage", i);
                fftShader.SetTexture(kernelIFFTHorizontal, "ButterflyTex", butterflyTexture);
                SetIFFTBuffers(kernelIFFTHorizontal, pingPong, lodIndex);
                Dispatch(fftShader, kernelIFFTHorizontal);
                pingPong = !pingPong;
            }

            for (int i = 0; i < stages; i++)
            {
                fftShader.SetInt("Stage", i);
                fftShader.SetTexture(kernelIFFTVertical, "ButterflyTex", butterflyTexture);
                SetIFFTBuffers(kernelIFFTVertical, pingPong, lodIndex);
                Dispatch(fftShader, kernelIFFTVertical);
                pingPong = !pingPong;
            }

            if (pingPong)
            {
                fftShader.SetTexture(kernelFinalize, "Input_H", spectrumH[lodIndex]);
                fftShader.SetTexture(kernelFinalize, "Input_Dx", spectrumDx[lodIndex]);
                fftShader.SetTexture(kernelFinalize, "Input_Dz", spectrumDz[lodIndex]);
            }
            else
            {
                fftShader.SetTexture(kernelFinalize, "Input_H", pingPongH[lodIndex]);
                fftShader.SetTexture(kernelFinalize, "Input_Dx", pingPongDx[lodIndex]);
                fftShader.SetTexture(kernelFinalize, "Input_Dz", pingPongDz[lodIndex]);
            }

            fftShader.SetFloat("LodAmplitude", settings.lodAmplitudes[lodIndex]);
            fftShader.SetTexture(kernelFinalize, "DisplacementMap", displacementMaps[lodIndex]);
            Dispatch(fftShader, kernelFinalize);
        }

        void SetIFFTBuffers(int kernel, bool pingPong, int lodIndex)
        {
            if (pingPong)
            {
                fftShader.SetTexture(kernel, "Input_H", spectrumH[lodIndex]);
                fftShader.SetTexture(kernel, "Input_Dx", spectrumDx[lodIndex]);
                fftShader.SetTexture(kernel, "Input_Dz", spectrumDz[lodIndex]);
                fftShader.SetTexture(kernel, "Output_H", pingPongH[lodIndex]);
                fftShader.SetTexture(kernel, "Output_Dx", pingPongDx[lodIndex]);
                fftShader.SetTexture(kernel, "Output_Dz", pingPongDz[lodIndex]);
            }
            else
            {
                fftShader.SetTexture(kernel, "Input_H", pingPongH[lodIndex]);
                fftShader.SetTexture(kernel, "Input_Dx", pingPongDx[lodIndex]);
                fftShader.SetTexture(kernel, "Input_Dz", pingPongDz[lodIndex]);
                fftShader.SetTexture(kernel, "Output_H", spectrumH[lodIndex]);
                fftShader.SetTexture(kernel, "Output_Dx", spectrumDx[lodIndex]);
                fftShader.SetTexture(kernel, "Output_Dz", spectrumDz[lodIndex]);
            }
        }

        void Dispatch(ComputeShader shader, int kernelId)
        {
            int threadGroups = (settings.resolution + 7) / 8;
            shader.Dispatch(kernelId, threadGroups, threadGroups, 1);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Release(h0Textures); Release(spectrumH); Release(spectrumDx); Release(spectrumDz);
            Release(pingPongH); Release(pingPongDx); Release(pingPongDz); Release(displacementMaps);
            UnityEngine.Object.Destroy(butterflyTexture);
            UnityEngine.Object.Destroy(fftShader);
        }
        private static void Release(RenderTexture[] textures)
        {
            if (textures == null) return;
            foreach (var texture in textures)
            {
                if (texture == null) continue;
                texture.Release();
                UnityEngine.Object.Destroy(texture);
            }
        }
    }
}
