using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;

namespace FluidSimulation
{
    // 停止時だけ圧縮する。計測中はバッファ付きCSVへ追記し、毎フレームのFlushは避ける。
    internal sealed class SimulationRecordingFile : IDisposable
    {
        public string CsvPath { get; }
        public string FramePath { get; }
        public string InfoPath { get; }
        public string ArchivePath => Path.ChangeExtension(CsvPath, ".zip");
        private StreamWriter frames;
        private readonly StringBuilder row = new(1024);
        private bool hasPreviousPosition;
        private Vector3 previousPosition;

        public SimulationRecordingFile(string directory)
        {
            Directory.CreateDirectory(directory);
            string name = "baseline-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            string path = Path.Combine(directory, name + ".csv");
            if (File.Exists(path)) path = Path.Combine(directory, name + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".csv");
            CsvPath = path;
            FramePath = Path.ChangeExtension(path, ".frames.csv");
            InfoPath = Path.ChangeExtension(path, ".json");
            frames = new StreamWriter(FramePath, false, new UTF8Encoding(false), 65536);
            frames.WriteLine("frame,elapsed_s,frame_ms,simulation_dt_s,swe_substeps,included_in_summary,focused,time_scale,apic_visible,ocean_visible,target_x,target_y,target_z,target_speed_m_s,move_x,move_y,jump_pressed,camera_valid,camera_x,camera_y,camera_z,camera_forward_x,camera_forward_y,camera_forward_z,camera_fov,look_held,zoom_scroll,mouse_x,mouse_y,mouse_held,water_input_blocked,water_requested,water_applied,water_x,water_z,water_vx,water_vz,water_speed_m_s,world_offset_x,world_offset_z,screen_width,screen_height,render_scale,vsync_count,target_frame_rate");
        }

        public void Record(SimulationRecordingContext context, int frame, double elapsed, float wallSeconds,
            float simulatedSeconds, int substeps, bool included, WaterInteraction applied, Vector2 offset)
        {
            float speed = hasPreviousPosition && wallSeconds > 0
                ? Vector3.Distance(context.TargetPosition, previousPosition) / wallSeconds : 0;
            previousPosition = context.TargetPosition;
            hasPreviousPosition = true;
            row.Clear();
            Add(frame); Add(elapsed); Add(wallSeconds * 1000); Add(simulatedSeconds); Add(substeps);
            Add(included); Add(Application.isFocused); Add(Time.timeScale);
            Add(context.ApicVisible); Add(context.OceanVisible);
            Add(context.TargetPosition); Add(speed); Add(context.MoveInput); Add(context.JumpPressed);
            Add(context.HasCamera); Add(context.CameraPosition); Add(context.CameraForward); Add(context.CameraFieldOfView);
            Add(context.LookHeld); Add(context.ZoomScroll); Add(context.MousePosition); Add(context.MouseHeld);
            Add(context.WaterInputBlocked); Add(context.RequestedInteraction.Active); Add(applied.Active);
            Add(context.RequestedInteraction.Position); Add(context.RequestedInteraction.Velocity);
            Add(applied.Active ? applied.Velocity.magnitude : 0); Add(offset);
            Add(Screen.width); Add(Screen.height);
            var pipeline = UnityEngine.Rendering.Universal.UniversalRenderPipeline.asset;
            Add(pipeline != null ? pipeline.renderScale : 1);
            Add(QualitySettings.vSyncCount); Add(Application.targetFrameRate);
            row.Length--; // 最後の区切りだけ除く。
            frames.WriteLine(row.ToString());
        }

        private void Add(bool value) => row.Append(value ? "1," : "0,");
        private void Add(Vector2 value) { Add(value.x); Add(value.y); }
        private void Add(Vector3 value) { Add(value.x); Add(value.y); Add(value.z); }
        private void Add(double value)
        {
            if (double.IsFinite(value)) row.Append(value.ToString("G17", CultureInfo.InvariantCulture));
            row.Append(',');
        }
        public void Flush() => frames?.Flush();

        public string Complete()
        {
            Dispose();
            using var output = new FileStream(ArchivePath, FileMode.CreateNew);
            using var archive = new ZipArchive(output, ZipArchiveMode.Create);
            foreach (string path in new[] { CsvPath, FramePath, InfoPath })
            {
                var entry = archive.CreateEntry(Path.GetFileName(path), System.IO.Compression.CompressionLevel.Fastest);
                using var input = File.OpenRead(path);
                using var destination = entry.Open();
                input.CopyTo(destination);
            }
            using var notes = new StreamWriter(archive.CreateEntry("README.txt").Open(), new UTF8Encoding(false));
            notes.Write(Notes);
            return ArchivePath;
        }

        // 列の意味と時間の対応関係も同梱し、PCを触った本人への聞き取りを不要にする。
        private const string Notes =
            "REIMU performance recording / 計測ログ\n" +
            "このZIPをそのまま送ってください。元のCSV・JSONも同じフォルダに残しています。\n" +
            "baseline-*.csv: 時間窓ごとのフレーム時間、CPU/GPU時間、粒子数、活動タイル数。\n" +
            "*.frames.csv: 各フレームの操作と視点。frameとelapsed_sで集計CSVに対応します。\n" +
            "*.json: PC、描画環境、解像度、シミュレーション設定。\n" +
            "frame_msはそのUpdateで得た実時間間隔です。入力はそのフレーム、カメラはLateUpdate後です。\n" +
            "CPU/GPU時間は遅れて届いた値を集計しています。同じ行の操作との厳密な1フレーム対応ではありません。\n" +
            "live_particles等は時間窓の末尾でGPU集計したスナップショットで、窓内平均ではありません。\n" +
            "GPU時間の空欄は未取得です。0msという意味ではありません。工程別GPU時間は含みません。\n" +
            "included_in_summary=0はウォームアップまたは無効な時間間隔です。停止中はsimulation_dt_s=0、swe_substeps=0です。\n" +
            "target_speed_m_sは追従対象の実際の移動速度。move_x/yは左右/前後の入力、jump_pressedはジャンプ押下。\n" +
            "camera_forward_*はワールド座標の視線方向、camera_fovは視野角、look_heldは視点操作ボタン、zoom_scrollはホイール入力。\n" +
            "mouse_x/yは画面左下原点。water_requestedは操作入力、water_appliedは計算領域・設定を考慮して実際に適用した入力。\n" +
            "water_x/z、water_vx/vzは水平面の操作位置と速度。water_speed_m_sは適用中の速度です。\n" +
            "apic_visible/ocean_visibleはAPIC水塊とSWE・FFT水面の表示状態。focused=0は非アクティブ。\n" +
            "render_scale、vsync_count、target_frame_rateで描画品質やフレーム上限の影響を確認できます。\n";

        public void Dispose() { frames?.Dispose(); frames = null; }
    }
}
