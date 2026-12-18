using System;
using Unity.Profiling;
using UnityEngine;

namespace FluidSimulation
{
    public sealed class FftOceanSimulation : IOceanWaveField, IDisposable
    {
        private static readonly ProfilerMarker UpdateMarker = new("CoupledFluid.FFT.Update");
        // 高さ・X変位・Z変位の読み書き2組で、共有メモリ24KiBに収まる上限。
        private const int MaxSharedIfftSize = 512;

        private readonly FftOceanSettings settings;
        private readonly ComputeShader fftShader;
        private readonly int stageCount;
        private readonly bool useSharedIfft;
        private int sharedLinesPerGroup;
        private bool disposed;

        private RenderTexture[] h0Textures;
        private ComplexDisplacementTextures[] spectrumTextures;
        private ComplexDisplacementTextures[] scratchTextures;
        private RenderTexture[] displacementMaps;

        private Texture2D butterflyTexture;
        private int kernelInit, kernelUpdate;
        private int kernelIfftHorizontal, kernelIfftVertical, kernelFinalize;

        public bool IsReady => !disposed && displacementMaps != null;
        public Texture GetDisplacement(int cascade) => displacementMaps[cascade];
        public float GetDomainSize(int cascade) => settings.domainSizes[cascade];

        // 高さ・X変位・Z変位を、実部と虚部を持つ3枚のテクスチャでまとめて扱う。
        // IFFTの途中では、波数空間から位置空間へ段階的に変換される。
        private sealed class ComplexDisplacementTextures : IDisposable
        {
            public readonly RenderTexture Height;
            public readonly RenderTexture X;
            public readonly RenderTexture Z;

            public ComplexDisplacementTextures(int resolution)
            {
                try
                {
                    Height = CreateRenderTexture(resolution, RenderTextureFormat.RGFloat);
                    X = CreateRenderTexture(resolution, RenderTextureFormat.RGFloat);
                    Z = CreateRenderTexture(resolution, RenderTextureFormat.RGFloat);
                }
                catch { Dispose(); throw; }
            }

            public void Dispose()
            {
                Release(Height);
                Release(X);
                Release(Z);
            }
        }

        public FftOceanSimulation(FftOceanSettings settings, ComputeShader shader)
        {
            settings.Validate();
            this.settings = settings.Copy();
            if (shader == null) throw new ArgumentException("FFT compute shader is required.");
            try
            {
                fftShader = UnityEngine.Object.Instantiate(shader);
                stageCount = (int)Mathf.Log(settings.resolution, 2);
                useSharedIfft = settings.resolution <= MaxSharedIfftSize;
                if (useSharedIfft && settings.resolution > 8)
                    fftShader.EnableKeyword($"FFT_SIZE_{settings.resolution}");
                CacheKernels();
                InitializeTextures();
                Create_ButterflyTexture();
                GenerateInitialSpectrum();
                Tick(0);
            }
            catch { Dispose(); throw; }
        }

        private void CacheKernels()
        {
            kernelInit = RequiredKernel.Find(fftShader, "InitJonswap");
            kernelUpdate = RequiredKernel.Find(fftShader, "UpdateTimeSpectrum");
            string stageSuffix = useSharedIfft ? "" : "Stage";
            kernelIfftHorizontal = RequiredKernel.Find(fftShader, "IfftHorizontal" + stageSuffix);
            kernelIfftVertical = RequiredKernel.Find(fftShader, "IfftVertical" + stageSuffix);
            kernelFinalize = RequiredKernel.Find(fftShader, "IfftFinalize");

            if (useSharedIfft)
            {
                fftShader.GetKernelThreadGroupSizes(kernelIfftHorizontal, out _, out uint lines, out _);
                sharedLinesPerGroup = (int)lines;
            }
        }

        public void Tick(float time)
        {
            if (disposed) throw new ObjectDisposedException(nameof(FftOceanSimulation));
            using (SimulationGpuTimings.MeasureFft(this))
            using (UpdateMarker.Auto()) {
                for (int cascade = 0; cascade < settings.lodCount; cascade++)
                {
                    UpdateTimeDependentSpectrum(cascade, time);
                    RunIfft(cascade);
                }
            }
        }

        private void InitializeTextures()
        {
            h0Textures = new RenderTexture[settings.lodCount];
            spectrumTextures = new ComplexDisplacementTextures[settings.lodCount];
            scratchTextures = new ComplexDisplacementTextures[settings.lodCount];
            displacementMaps = new RenderTexture[settings.lodCount];

            for (int cascade = 0; cascade < settings.lodCount; cascade++)
            {
                h0Textures[cascade] = CreateRenderTexture(settings.resolution, RenderTextureFormat.ARGBFloat);
                spectrumTextures[cascade] = new ComplexDisplacementTextures(settings.resolution);
                scratchTextures[cascade] = new ComplexDisplacementTextures(settings.resolution);
                displacementMaps[cascade] = CreateRenderTexture(settings.resolution, RenderTextureFormat.ARGBFloat);
            }
        }

        private static RenderTexture CreateRenderTexture(int size, RenderTextureFormat format)
        {
            RenderTexture rt = new RenderTexture(size, size, 0, format);
            rt.enableRandomWrite = true;
            rt.wrapMode = TextureWrapMode.Repeat;
            rt.filterMode = FilterMode.Bilinear;
            if (!rt.Create())
            {
                UnityEngine.Object.Destroy(rt);
                throw new InvalidOperationException("Could not create FFT render texture.");
            }
            return rt;
        }

        // 各段の入力位置と回転子を事前計算する。実際の合成はGPUで行う。
        private void Create_ButterflyTexture()
        {
            butterflyTexture = new Texture2D(stageCount, settings.resolution, TextureFormat.RGBAFloat, false, true);
            Color[] entries = new Color[settings.resolution * stageCount];

            for (int stage = 0; stage < stageCount; stage++)
            {
                // 段ごとに2点、4点、8点……の逆変換を組み立てる。
                int groupSize = 2 << stage;
                int halfSize = groupSize >> 1;

                for (int outputIndex = 0; outputIndex < settings.resolution; outputIndex++)
                {
                    int indexInGroup = outputIndex % groupSize;
                    bool subtractOdd = indexInGroup >= halfSize;
                    int pairIndex = indexInGroup % halfSize;

                    // 逆変換の回転子 W = exp(+i * 2PI * pairIndex / groupSize)。
                    float angle = 2.0f * Mathf.PI * pairIndex / groupSize;
                    float twiddleRe = Mathf.Cos(angle);
                    float twiddleIm = Mathf.Sin(angle);

                    // E - W*O も、負号を含む回転子なら E + (-W)*O として計算できる。
                    if (subtractOdd)
                    {
                        twiddleRe = -twiddleRe;
                        twiddleIm = -twiddleIm;
                    }

                    int evenIndex = subtractOdd ? outputIndex - halfSize : outputIndex;
                    int oddIndex = evenIndex + halfSize;

                    // 偶数・奇数への再帰的な分割に相当する並べ替えを、最初の読出しに含める。
                    // 例: 4点なら 0, 1, 2, 3 → 0, 2, 1, 3。
                    if (stage == 0)
                    {
                        evenIndex = ReverseBits(evenIndex, stageCount);
                        oddIndex = ReverseBits(oddIndex, stageCount);
                    }

                    // GPU側のButterflyEntryに対応するRGBAの配置。
                    entries[stage + outputIndex * stageCount] = new Color(twiddleRe, twiddleIm, evenIndex, oddIndex);
                }
            }
            butterflyTexture.SetPixels(entries);
            butterflyTexture.Apply();
        }

        private static int ReverseBits(int index, int bits)
        {
            int rev = 0;
            for (int i = 0; i < bits; i++)
            {
                rev = (rev << 1) | ((index >> i) & 1);
            }
            return rev;
        }

        private void GenerateInitialSpectrum()
        {
            for (int cascade = 0; cascade < settings.lodCount; cascade++)
            {
                fftShader.SetTexture(kernelInit, "_H0", h0Textures[cascade]);
                fftShader.SetInt("N", settings.resolution);
                fftShader.SetFloat("Length", settings.domainSizes[cascade]);
                fftShader.SetFloat("Gravity", 9.81f);
                fftShader.SetFloat("WindSpeed", settings.windSpeed);
                fftShader.SetFloat("WindDirection", settings.windDirection * Mathf.Deg2Rad);
                fftShader.SetFloat("Fetch", settings.fetch);
                fftShader.SetFloat("PeakEnhancement", settings.peakEnhancement);
                fftShader.SetFloat("SpreadStrength", settings.spreadStrength);

                Dispatch(kernelInit);
            }
        }

        private void UpdateTimeDependentSpectrum(int cascade, float time)
        {
            ComplexDisplacementTextures spectrum = spectrumTextures[cascade];
            fftShader.SetTexture(kernelUpdate, "_H0", h0Textures[cascade]);
            fftShader.SetTexture(kernelUpdate, "_HSpectrumWrite", spectrum.Height);
            fftShader.SetTexture(kernelUpdate, "_DxSpectrumWrite", spectrum.X);
            fftShader.SetTexture(kernelUpdate, "_DzSpectrumWrite", spectrum.Z);

            fftShader.SetInt("N", settings.resolution);
            fftShader.SetFloat("Length", settings.domainSizes[cascade]);
            fftShader.SetFloat("Gravity", 9.81f);
            fftShader.SetFloat("Time", time);

            Dispatch(kernelUpdate);
        }

        private void RunIfft(int cascade)
        {
            ComplexDisplacementTextures read = spectrumTextures[cascade];
            ComplexDisplacementTextures write = scratchTextures[cascade];

            // 2次元の逆変換は、各行の逆変換 → 各列の逆変換に分けられる。
            RunIfftAxis(kernelIfftHorizontal, ref read, ref write);
            RunIfftAxis(kernelIfftVertical, ref read, ref write);

            // read は常に最後に書き込まれた結果を指す。
            SetIfftReadTextures(kernelFinalize, read);
            fftShader.SetFloat("LodAmplitude", settings.lodAmplitudes[cascade]);
            fftShader.SetTexture(kernelFinalize, "DisplacementMap", displacementMaps[cascade]);
            Dispatch(kernelFinalize);
        }

        private void RunIfftAxis(int kernel, ref ComplexDisplacementTextures read, ref ComplexDisplacementTextures write)
        {
            fftShader.SetTexture(kernel, "_ButterflyTex", butterflyTexture);
            if (useSharedIfft)
            {
                // 1グループが行・列の全段を担当する。Nとグループ内の行数はともに2の累乗。
                fftShader.SetInt("StageCount", stageCount);
                SetIfftReadTextures(kernel, read);
                SetIfftWriteTextures(kernel, write);
                fftShader.Dispatch(kernel, settings.resolution / sharedLinesPerGroup, 1, 1);
                (read, write) = (write, read);
                return;
            }

            // 共有メモリに収まらない大きな解像度では、段ごとのDispatchを使う。
            for (int stage = 0; stage < stageCount; stage++)
            {
                fftShader.SetInt("Stage", stage);
                SetIfftReadTextures(kernel, read);
                SetIfftWriteTextures(kernel, write);
                Dispatch(kernel);

                // 次の段は、今回の出力を入力として読む。GPUテクスチャ自体のコピーは行わない。
                (read, write) = (write, read);
            }
        }

        private void SetIfftReadTextures(int kernel, ComplexDisplacementTextures read)
        {
            fftShader.SetTexture(kernel, "_HRead", read.Height);
            fftShader.SetTexture(kernel, "_DxRead", read.X);
            fftShader.SetTexture(kernel, "_DzRead", read.Z);
        }

        private void SetIfftWriteTextures(int kernel, ComplexDisplacementTextures write)
        {
            fftShader.SetTexture(kernel, "_HWrite", write.Height);
            fftShader.SetTexture(kernel, "_DxWrite", write.X);
            fftShader.SetTexture(kernel, "_DzWrite", write.Z);
        }

        private void Dispatch(int kernel)
        {
            int threadGroups = (settings.resolution + 7) / 8;
            fftShader.Dispatch(kernel, threadGroups, threadGroups, 1);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Release(h0Textures);
            Release(spectrumTextures);
            Release(scratchTextures);
            Release(displacementMaps);
            UnityEngine.Object.Destroy(butterflyTexture);
            UnityEngine.Object.Destroy(fftShader);
        }

        private static void Release(ComplexDisplacementTextures[] textures)
        {
            if (textures == null) return;
            foreach (var texture in textures) texture?.Dispose();
        }

        private static void Release(RenderTexture[] textures)
        {
            if (textures == null) return;
            foreach (var texture in textures) Release(texture);
        }

        private static void Release(RenderTexture texture)
        {
            if (texture == null) return;
            texture.Release();
            UnityEngine.Object.Destroy(texture);
        }
    }
}
