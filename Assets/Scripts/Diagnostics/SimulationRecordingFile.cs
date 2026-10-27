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
        private const string ArchiveFolderName = "計測データ";
        // Windows/Linuxでは実行ファイルの隣。Editorではプロジェクト直下に保存する。
        public static string BuildDirectory => Path.GetFullPath(Path.Combine(Application.dataPath,
            !Application.isEditor && Application.platform == RuntimePlatform.OSXPlayer ? "../.." : ".."));
        public static string ArchiveDirectory => Path.Combine(BuildDirectory, ArchiveFolderName);
        public string CsvPath { get; }
        public string FramePath { get; }
        public string InfoPath { get; }
        public string ArchivePath { get; }
        private StreamWriter frames;
        private readonly StringBuilder row = new(1024);
        private bool hasPreviousPosition;
        private Vector3 previousPosition;

        public SimulationRecordingFile(string directory)
        {
            string temporaryDirectory = Path.Combine(directory, "temp");
            string archiveDirectory = Path.Combine(directory, ArchiveFolderName);
            Directory.CreateDirectory(temporaryDirectory);
            Directory.CreateDirectory(archiveDirectory);
            string name = "baseline-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            string path = Path.Combine(temporaryDirectory, name + ".csv");
            if (File.Exists(path) || File.Exists(Path.Combine(archiveDirectory, name + ".zip")))
                path = Path.Combine(temporaryDirectory, name + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".csv");
            CsvPath = path;
            FramePath = Path.ChangeExtension(path, ".frames.csv");
            InfoPath = Path.ChangeExtension(path, ".json");
            ArchivePath = Path.Combine(archiveDirectory, Path.GetFileNameWithoutExtension(path) + ".zip");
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
            row.Length--;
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
            return ArchivePath;
        }
        public void Dispose() { frames?.Dispose(); frames = null; }
    }
}
