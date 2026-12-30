using System.Text;
using Microsoft.Data.Sqlite;
using WaveStudio.Core.Models;
using WaveStudio.Core.Serialization;

namespace WaveStudio.Storage.Sqlite;

public sealed class SchemaBootstrapper
{
    public const int CurrentSchemaVersion = 1;

    private readonly SqliteDatabase _database;
    private readonly string _templatesRoot;

    public SchemaBootstrapper(SqliteDatabase database, string? templatesRoot = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        _database = database;
        _templatesRoot = string.IsNullOrWhiteSpace(templatesRoot)
            ? SqliteDatabase.GetDefaultTemplatesRoot()
            : Path.GetFullPath(templatesRoot);
    }

    public string TemplatesRoot => _templatesRoot;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (SqliteCommand cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    version INTEGER PRIMARY KEY,
                    applied_at_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS projects (
                    project_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    folder_path TEXT NOT NULL UNIQUE,
                    project_json_path TEXT NOT NULL,
                    thumbnail_path TEXT,
                    aspect_preset TEXT NOT NULL,
                    fps INTEGER NOT NULL,
                    duration_us INTEGER NOT NULL DEFAULT 0,
                    has_missing_media INTEGER NOT NULL DEFAULT 0,
                    created_at_utc TEXT NOT NULL,
                    updated_at_utc TEXT NOT NULL,
                    last_opened_at_utc TEXT
                );

                CREATE INDEX IF NOT EXISTS idx_projects_last_opened ON projects(last_opened_at_utc DESC);
                CREATE INDEX IF NOT EXISTS idx_projects_updated ON projects(updated_at_utc DESC);

                CREATE TABLE IF NOT EXISTS templates (
                    template_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    description TEXT,
                    is_built_in INTEGER NOT NULL DEFAULT 0,
                    folder_path TEXT NOT NULL UNIQUE,
                    thumbnail_path TEXT,
                    aspect_preset TEXT NOT NULL,
                    fps INTEGER NOT NULL,
                    created_at_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS app_preferences (
                    key TEXT PRIMARY KEY,
                    value_json TEXT NOT NULL,
                    updated_at_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS workspace_layouts (
                    layout_id TEXT PRIMARY KEY,
                    left_panel_width REAL NOT NULL DEFAULT 280,
                    right_panel_width REAL NOT NULL DEFAULT 320,
                    timeline_height REAL NOT NULL DEFAULT 280,
                    left_panel_collapsed INTEGER NOT NULL DEFAULT 0,
                    right_panel_collapsed INTEGER NOT NULL DEFAULT 0,
                    timeline_collapsed INTEGER NOT NULL DEFAULT 0,
                    left_active_tab TEXT NOT NULL DEFAULT 'Assets',
                    window_width REAL,
                    window_height REAL,
                    window_left REAL,
                    window_top REAL,
                    is_maximized INTEGER NOT NULL DEFAULT 0,
                    is_keyframe_timeline_expanded INTEGER NOT NULL DEFAULT 0,
                    keyframe_timeline_height REAL NOT NULL DEFAULT 200,
                    updated_at_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS asset_metadata_cache (
                    path_hash TEXT PRIMARY KEY,
                    full_path TEXT NOT NULL,
                    file_size_bytes INTEGER NOT NULL,
                    last_write_utc TEXT NOT NULL,
                    media_type TEXT NOT NULL,
                    duration_us INTEGER,
                    width INTEGER,
                    height INTEGER,
                    codec_summary TEXT,
                    cached_at_utc TEXT NOT NULL
                );
                """;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await EnsureWorkspaceLayoutColumnsAsync(conn, tx, ct).ConfigureAwait(false);

        string nowUtc = DateTimeOffset.UtcNow.ToString("O");
        await using (SqliteCommand migCmd = conn.CreateCommand())
        {
            migCmd.Transaction = tx;
            migCmd.CommandText = "INSERT OR IGNORE INTO schema_migrations (version, applied_at_utc) VALUES ($ver, $now);";
            migCmd.Parameters.AddWithValue("$ver", CurrentSchemaVersion);
            migCmd.Parameters.AddWithValue("$now", nowUtc);
            await migCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await SeedBuiltInTemplatesAsync(conn, tx, nowUtc, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private static async Task EnsureWorkspaceLayoutColumnsAsync(
        SqliteConnection conn,
        SqliteTransaction tx,
        CancellationToken ct)
    {
        var existingColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (SqliteCommand infoCmd = conn.CreateCommand())
        {
            infoCmd.Transaction = tx;
            infoCmd.CommandText = "PRAGMA table_info(workspace_layouts);";
            await using SqliteDataReader reader = await infoCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                existingColumns.Add(reader.GetString(1));
            }
        }

        if (!existingColumns.Contains("is_keyframe_timeline_expanded"))
        {
            await using SqliteCommand alter = conn.CreateCommand();
            alter.Transaction = tx;
            alter.CommandText = "ALTER TABLE workspace_layouts ADD COLUMN is_keyframe_timeline_expanded INTEGER NOT NULL DEFAULT 0;";
            await alter.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (!existingColumns.Contains("keyframe_timeline_height"))
        {
            await using SqliteCommand alter = conn.CreateCommand();
            alter.Transaction = tx;
            alter.CommandText = "ALTER TABLE workspace_layouts ADD COLUMN keyframe_timeline_height REAL NOT NULL DEFAULT 200;";
            await alter.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task SeedBuiltInTemplatesAsync(
        SqliteConnection conn,
        SqliteTransaction tx,
        string nowUtc,
        CancellationToken ct)
    {
        string builtInRoot = Path.Combine(_templatesRoot, "BuiltIn");
        Directory.CreateDirectory(builtInRoot);

        (string Id, string Name, string Description, CanvasPreset Preset, int Fps, Project Project)[] starters =
        [
            (
                "builtin-16x9-night-spectrum",
                "16:9 Night Spectrum",
                "Landscape 1080p60 starter with Spectrum bars, Bass Pulse, and Title overlay.",
                CanvasPreset.Landscape16x9,
                60,
                CreateNightSpectrumProject()
            ),
            (
                "builtin-9x16-tiktok-pulse",
                "9:16 TikTok Pulse",
                "Portrait 1080x1920 60fps starter with Circle visualizer, Beat Flash, and Bass Pulse.",
                CanvasPreset.Portrait9x16,
                60,
                CreateTikTokPulseProject()
            ),
            (
                "builtin-1x1-minimal-circle",
                "1:1 Minimal Circle",
                "Square 1080x1080 30fps starter with clean centered Circle visualizer.",
                CanvasPreset.Square1x1,
                30,
                CreateMinimalCircleProject()
            )
        ];

        foreach (var starter in starters)
        {
            string folder = Path.Combine(builtInRoot, starter.Id);
            Directory.CreateDirectory(folder);
            Directory.CreateDirectory(Path.Combine(folder, "Assets"));

            string projectJsonPath = Path.Combine(folder, "project.json");
            if (!File.Exists(projectJsonPath))
            {
                string json = ProjectSerializer.Serialize(starter.Project);
                await File.WriteAllTextAsync(projectJsonPath, json, new UTF8Encoding(false), ct).ConfigureAwait(false);
            }

            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT OR IGNORE INTO templates (
                    template_id, name, description, is_built_in, folder_path, thumbnail_path, aspect_preset, fps, created_at_utc
                ) VALUES (
                    $id, $name, $desc, 1, $folder, NULL, $preset, $fps, $created
                );
                """;
            cmd.Parameters.AddWithValue("$id", starter.Id);
            cmd.Parameters.AddWithValue("$name", starter.Name);
            cmd.Parameters.AddWithValue("$desc", starter.Description);
            cmd.Parameters.AddWithValue("$folder", folder);
            cmd.Parameters.AddWithValue("$preset", starter.Preset.ToString());
            cmd.Parameters.AddWithValue("$fps", starter.Fps);
            cmd.Parameters.AddWithValue("$created", nowUtc);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static Project CreateNightSpectrumProject()
    {
        Project project = Project.CreateDefault("16:9 Night Spectrum", CanvasPreset.Landscape16x9, 60);
        project.Tracks.Insert(0, new Track
        {
            Id = "track_text_01",
            Name = "Title & Artist",
            Type = TrackType.Text,
            ZOrder = 40,
            Clips =
            [
                new Clip
                {
                    Id = "clip_title_01",
                    Name = "Track Title",
                    Type = TrackType.Text,
                    StartUs = 0,
                    DurationUs = 30_000_000,
                    SourceInUs = 0,
                    SourceOutUs = 30_000_000,
                    TimingBehavior = TimingBehavior.FullTrack,
                    EndBehavior = EndBehavior.HoldLastFrame,
                    Transform = new Transform2D { X = ModulatedFloat.From(0.5), Y = ModulatedFloat.From(0.84) },
                    Text = new TextPayload { Content = "TRACK TITLE\nArtist Name", FontSize = 42 }
                }
            ]
        });
        project.Tracks.Insert(1, new Track
        {
            Id = "track_fx_01",
            Name = "Bass Pulse",
            Type = TrackType.Effect,
            ZOrder = 30,
            Clips =
            [
                new Clip
                {
                    Id = "clip_fx_bass_01",
                    Name = "Bass Pulse",
                    Type = TrackType.Effect,
                    StartUs = 0,
                    DurationUs = 30_000_000,
                    SourceInUs = 0,
                    SourceOutUs = 30_000_000,
                    TimingBehavior = TimingBehavior.FullTrack,
                    EndBehavior = EndBehavior.HoldLastFrame,
                    Effect = EffectPayload.CreateBassPulse()
                }
            ]
        });
        project.Tracks.Single(t => t.Type == TrackType.Visualizer).Clips.Add(new Clip
        {
            Id = "clip_viz_spec_01",
            Name = "Night Spectrum",
            Type = TrackType.Visualizer,
            StartUs = 0,
            DurationUs = 30_000_000,
            SourceInUs = 0,
            SourceOutUs = 30_000_000,
            TimingBehavior = TimingBehavior.FullTrack,
            EndBehavior = EndBehavior.HoldLastFrame,
            Transform = new Transform2D { X = ModulatedFloat.From(0.5), Y = ModulatedFloat.From(0.55) },
            Visualizer = new VisualizerPayload { Style = VisualizerStyle.Spectrum, BarCount = 64 }
        });
        return project;
    }

    private static Project CreateTikTokPulseProject()
    {
        Project project = Project.CreateDefault("9:16 TikTok Pulse", CanvasPreset.Portrait9x16, 60);
        project.Tracks.Insert(0, new Track
        {
            Id = "track_fx_flash",
            Name = "Beat Flash",
            Type = TrackType.Effect,
            ZOrder = 40,
            Clips =
            [
                new Clip
                {
                    Id = "clip_fx_flash_01",
                    Name = "Beat Flash",
                    Type = TrackType.Effect,
                    StartUs = 0,
                    DurationUs = 30_000_000,
                    SourceInUs = 0,
                    SourceOutUs = 30_000_000,
                    TimingBehavior = TimingBehavior.FullTrack,
                    EndBehavior = EndBehavior.HoldLastFrame,
                    Effect = EffectPayload.CreateBeatFlash()
                }
            ]
        });
        project.Tracks.Single(t => t.Type == TrackType.Visualizer).Clips.Add(new Clip
        {
            Id = "clip_viz_circle_01",
            Name = "Pulse Circle",
            Type = TrackType.Visualizer,
            StartUs = 0,
            DurationUs = 30_000_000,
            SourceInUs = 0,
            SourceOutUs = 30_000_000,
            TimingBehavior = TimingBehavior.FullTrack,
            EndBehavior = EndBehavior.HoldLastFrame,
            Transform = new Transform2D { X = ModulatedFloat.From(0.5), Y = ModulatedFloat.From(0.45) },
            Visualizer = new VisualizerPayload { Style = VisualizerStyle.Circle, Size = 0.48, BarCount = 64 }
        });
        return project;
    }

    private static Project CreateMinimalCircleProject()
    {
        Project project = Project.CreateDefault("1:1 Minimal Circle", CanvasPreset.Square1x1, 30);
        project.Tracks.Single(t => t.Type == TrackType.Visualizer).Clips.Add(new Clip
        {
            Id = "clip_viz_min_01",
            Name = "Minimal Circle",
            Type = TrackType.Visualizer,
            StartUs = 0,
            DurationUs = 30_000_000,
            SourceInUs = 0,
            SourceOutUs = 30_000_000,
            TimingBehavior = TimingBehavior.FullTrack,
            EndBehavior = EndBehavior.HoldLastFrame,
            Transform = new Transform2D { X = ModulatedFloat.From(0.5), Y = ModulatedFloat.From(0.5) },
            Visualizer = new VisualizerPayload { Style = VisualizerStyle.Circle, Size = 0.40, BarCount = 48 }
        });
        return project;
    }
}
