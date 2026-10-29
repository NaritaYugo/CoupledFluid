using System;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;

namespace FluidSimulation
{
    // CPU側のDispatch呼出時間ではなく、グラフィックスキュー上の区間を測る。
    // Recorderを利用できるDevelopment Build / Editorで、記録中だけ有効にする。
    internal sealed class SimulationGpuTimings : IDisposable
    {
        internal enum Stage
        {
            Fft, Swe, ApicClear, ApicAdvect, ApicP2G, ApicPressure, ApicG2P,
            Coupling, SurfaceDensity, SsfrClassify, SsfrParticles, SsfrTiles,
            SsfrFilter, SsfrComposite, SsfrFoam, Transparents, Diagnostics,
            ApicActiveList, ApicParticleAdvect, ApicScatter, ApicTileBuild,
            ApicGridVelocity, ApicPressureBuild, ApicPressureIterate, ApicPressureProject
        }

        [Serializable]
        internal sealed class StageInfo
        {
            public string column, description, parent;
            internal StageInfo(string column, string description, string parent = "")
            { this.column = column; this.description = description; this.parent = parent; }
        }

        internal static readonly StageInfo[] Stages =
        {
            new("fft", "FFT全カスケードのスペクトル更新・IFFT"),
            new("swe", "SWE全サブステップ・泡更新・波速測定"),
            new("apic_clear", "APIC格子・圧力行列・残差のクリア"),
            new("apic_advect", "粒子移流・活動粒子一覧と間接引数の更新"),
            new("apic_p2g", "P2G・活動タイル一覧・速度正規化・発散"),
            new("apic_pressure", "圧力行列の構築・反復解法・速度修正"),
            new("apic_g2p", "格子から粒子への速度・アフィン行列の転写"),
            new("coupling", "移送量クリア・凝縮・SWEへの移送と入力反映・昇華の合計"),
            new("surface_density", "SSFR用の粒子密集度の準備"),
            new("ssfr_classify", "カメラごとの可視粒子分類"),
            new("ssfr_particles", "水粒子の前面深度・厚さ・裏面深度描画"),
            new("ssfr_tiles", "水と泡の画面上の活動タイル抽出の合計"),
            new("ssfr_filter", "水塊の深度・厚さの平滑化2パスの合計"),
            new("ssfr_composite", "水塊の屈折・吸収・散乱・反射と背景合成"),
            new("ssfr_foam", "泡密度描画と泡合成の合計"),
            new("transparents", "SWE・FFTを含む通常の透明描画全体。他の透明物も含む"),
            new("diagnostics", "粒子数集計・物理量集計など計測自身のGPU処理"),
            new("apic_active_list", "全粒子スロットの活動一覧作成・間接引数の更新", "apic_advect"),
            new("apic_particle_advect", "活動一覧の粒子移流・衝突処理", "apic_advect"),
            new("apic_scatter", "粒子から格子への質量・運動量の転写のみ", "apic_p2g"),
            new("apic_tile_build", "タイル印の全走査・活動一覧と間接引数の更新", "apic_p2g"),
            new("apic_grid_velocity", "活動格子の速度正規化・発散", "apic_p2g"),
            new("apic_pressure_build", "圧力セル分類・行列構築", "apic_pressure"),
            new("apic_pressure_iterate", "PCG/Jacobiの初期化・反復・最終残差計算", "apic_pressure"),
            new("apic_pressure_project", "圧力勾配による格子速度修正", "apic_pressure")
        };

        internal struct Summary
        {
            internal double[] means;
            internal int[] samples;
            internal int frames;

            internal string ToCsv()
            {
                var text = new StringBuilder();
                text.Append(frames.ToString(CultureInfo.InvariantCulture));
                for (int i = 0; i < Stages.Length; i++)
                {
                    text.Append(',');
                    if (means != null && double.IsFinite(means[i]))
                        text.Append(means[i].ToString("G17", CultureInfo.InvariantCulture));
                    text.Append(',').Append((samples?[i] ?? 0).ToString(CultureInfo.InvariantCulture));
                }
                return text.ToString();
            }
        }

        private sealed class Entry
        {
            internal ProfilingSampler sampler;
            internal CustomSampler marker;
            internal Recorder recorder;
        }

        private static int nextId;
        private static SimulationGpuTimings fftRecording;
        private readonly IOceanWaveField waves;
        private Entry[] entries;
        private CommandBuffer boundary;
        private readonly double[] sums = new double[Stages.Length];
        private readonly int[] samples = new int[Stages.Length];
        private readonly long[] latestTimes = new long[Stages.Length];
        private readonly int[] latestCounts = new int[Stages.Length];
        private int frames, lastFrame = -1, firstIncludedFrame = -1;
        private bool recording;
        internal string Status { get; private set; } = "not_recording";
        internal bool Enabled => recording && Status == "available";

        internal SimulationGpuTimings(IOceanWaveField waves) { this.waves = waves; }

        internal static string CsvHeader
        {
            get
            {
                var text = new StringBuilder("gpu_stage_frames");
                foreach (var stage in Stages)
                    text.Append(",gpu_").Append(stage.column).Append("_mean_ms,gpu_")
                        .Append(stage.column).Append("_samples");
                return text.ToString();
            }
        }

        internal void Start()
        {
            Stop();
            Status = !Debug.isDebugBuild ? "development_build_required"
                : !SystemInfo.supportsGpuRecorder ? "gpu_recorder_not_supported" : "available";
            if (Status != "available") return;
            if (fftRecording != null)
            {
                Status = "another_recording_active";
                return;
            }
            if (entries == null)
            {
                entries = new Entry[Stages.Length];
                int id = ++nextId;
                for (int i = 0; i < entries.Length; i++)
                {
                    string name = $"REIMU.GPU.{id}.{Stages[i].column}";
                    var sampler = new ProfilingSampler(name);
                    // 同じ名前なので、RenderGraphと直接Dispatchの区間は同じネイティブ記録先を使う。
                    var marker = CustomSampler.Create(name, true);
                    entries[i] = new Entry { sampler = sampler, marker = marker, recorder = marker.GetRecorder() };
                }
                // 名前付きCommandBufferの自動サンプルは、区間を別のバッファまで跨ぐ際に親子関係を壊す。
                boundary = new CommandBuffer();
            }
            foreach (var entry in entries)
            {
                if (!entry.recorder.isValid) { Status = "gpu_recorder_invalid"; return; }
            }
            // 読み出すRecorder自身を有効にする。ProfilingSampler内部のRecorderとは別の取得先。
            foreach (var entry in entries) entry.recorder.enabled = true;
            recording = true;
            fftRecording = this;
            frames = 0;
            lastFrame = firstIncludedFrame = -1;
            Array.Clear(sums, 0, sums.Length);
            Array.Clear(samples, 0, samples.Length);
        }

        internal ProfilingSampler GetSampler(Stage stage) => Enabled ? entries[(int)stage].sampler : null;

        internal Scope Measure(Stage stage)
        {
            if (!Enabled) return default;
            var marker = entries[(int)stage].marker;
            boundary.BeginSample(marker);
            Graphics.ExecuteCommandBuffer(boundary);
            boundary.Clear();
            return new Scope(this, marker);
        }

        internal static Scope MeasureFft(IOceanWaveField source) =>
            fftRecording != null && ReferenceEquals(fftRecording.waves, source)
                ? fftRecording.Measure(Stage.Fft) : default;

        internal readonly struct Scope : IDisposable
        {
            private readonly SimulationGpuTimings owner;
            private readonly CustomSampler marker;
            internal Scope(SimulationGpuTimings owner, CustomSampler marker)
            { this.owner = owner; this.marker = marker; }
            public void Dispose()
            {
                if (owner == null) return;
                owner.boundary.EndSample(marker);
                Graphics.ExecuteCommandBuffer(owner.boundary);
                owner.boundary.Clear();
            }
        }

        internal void Capture(bool include)
        {
            if (!Enabled || lastFrame == Time.frameCount) return;
            lastFrame = Time.frameCount;
            if (!include) { firstIncludedFrame = -1; return; }
            if (firstIncludedFrame < 0) firstIncludedFrame = Time.frameCount;
            // GPU Recorderは3フレーム遅延する。再開直後やウォームアップの値を混ぜない。
            if (Time.frameCount - firstIncludedFrame < 4) return;
            for (int i = 0; i < entries.Length; i++)
            {
                latestCounts[i] = entries[i].recorder.gpuSampleBlockCount;
                latestTimes[i] = entries[i].recorder.gpuElapsedNanoseconds;
            }
            AccumulateLatest();
        }

        private void AccumulateLatest()
        {
            bool received = false;
            foreach (int count in latestCounts) received |= count > 0;
            // 全項目が未取得のフレームを0msとして平均に入れない。
            if (!received) return;
            frames++;
            for (int i = 0; i < sums.Length; i++)
            {
                // 他の区間の結果が届いているフレームでは、実行されなかった区間は0ms。
                if (latestCounts[i] <= 0) continue;
                sums[i] += latestTimes[i] / 1000000.0;
                samples[i]++;
            }
        }

        internal Summary TakeSummary()
        {
            var means = new double[Stages.Length];
            for (int i = 0; i < means.Length; i++) means[i] = frames > 0 ? sums[i] / frames : double.NaN;
            var result = new Summary { means = means, samples = (int[])samples.Clone(), frames = frames };
            Array.Clear(sums, 0, sums.Length);
            Array.Clear(samples, 0, samples.Length);
            frames = 0;
            return result;
        }

        internal void Stop()
        {
            recording = false;
            if (ReferenceEquals(fftRecording, this)) fftRecording = null;
            if (entries != null)
                foreach (var entry in entries) entry.recorder.enabled = false;
        }

        public void Dispose() { Stop(); boundary?.Release(); boundary = null; }
    }
}
