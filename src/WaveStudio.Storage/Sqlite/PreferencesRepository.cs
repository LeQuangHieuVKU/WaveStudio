using System.Text.Json;
using Microsoft.Data.Sqlite;
using WaveStudio.Core.Abstractions;

namespace WaveStudio.Storage.Sqlite;

public sealed class PreferencesRepository(SqliteDatabase database) : IPreferencesRepository
{
    private const string KeyTheme = "theme";
    private const string KeyFfmpegPath = "ffmpeg_path";
    private const string KeyFfprobePath = "ffprobe_path";
    private const string KeyRenderAdapterPref = "render_adapter_pref";
    private const string KeyAutoCpuFallback = "auto_cpu_encoder_fallback";
    private const string KeyAutosaveIntervalSec = "autosave_interval_sec";
    private const string KeyPreviewQualityDefault = "preview_quality_default";
    private const string KeyPcmLruBytes = "pcm_lru_bytes";
    private const string KeySpectrumLruBytes = "spectrum_lru_bytes";
    private const string KeyDiskCacheCapBytes = "disk_cache_cap_bytes";
    private const string KeyCheckpointIntervalSec = "checkpoint_interval_sec";
    private const string KeyShortcutOverridesJson = "shortcut_overrides_json";
    private const string KeyDefaultProjectsRoot = "default_projects_root";

    private readonly SqliteDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<AppPreferences> LoadAsync(CancellationToken ct = default)
    {
        Dictionary<string, string> raw = new(StringComparer.Ordinal);

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT key, value_json FROM app_preferences;";

        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            raw[reader.GetString(0)] = reader.GetString(1);
        }

        AppPreferences defaults = AppPreferences.Default;

        return new AppPreferences(
            Theme: ParseEnum(raw, KeyTheme, defaults.Theme),
            FfmpegPath: ParseString(raw, KeyFfmpegPath, defaults.FfmpegPath),
            FfprobePath: ParseString(raw, KeyFfprobePath, defaults.FfprobePath),
            RenderAdapterPreference: ParseString(raw, KeyRenderAdapterPref, defaults.RenderAdapterPreference) ?? defaults.RenderAdapterPreference,
            AutoCpuEncoderFallback: ParseValue(raw, KeyAutoCpuFallback, defaults.AutoCpuEncoderFallback),
            AutosaveIntervalSeconds: ParseValue(raw, KeyAutosaveIntervalSec, defaults.AutosaveIntervalSeconds),
            PreviewQualityDefault: ParseEnum(raw, KeyPreviewQualityDefault, defaults.PreviewQualityDefault),
            PcmLruBytes: ParseValue(raw, KeyPcmLruBytes, defaults.PcmLruBytes),
            SpectrumLruBytes: ParseValue(raw, KeySpectrumLruBytes, defaults.SpectrumLruBytes),
            DiskCacheCapBytes: ParseValue(raw, KeyDiskCacheCapBytes, defaults.DiskCacheCapBytes),
            CheckpointIntervalSeconds: ParseValue(raw, KeyCheckpointIntervalSec, defaults.CheckpointIntervalSeconds),
            ShortcutOverridesJson: ParseString(raw, KeyShortcutOverridesJson, defaults.ShortcutOverridesJson),
            DefaultProjectsRoot: ParseString(raw, KeyDefaultProjectsRoot, defaults.DefaultProjectsRoot));
    }

    public async Task SaveAsync(AppPreferences preferences, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        string nowUtc = DateTimeOffset.UtcNow.ToString("O");
        (string Key, string ValueJson)[] entries =
        [
            (KeyTheme, JsonSerializer.Serialize(preferences.Theme.ToString())),
            (KeyFfmpegPath, JsonSerializer.Serialize(preferences.FfmpegPath)),
            (KeyFfprobePath, JsonSerializer.Serialize(preferences.FfprobePath)),
            (KeyRenderAdapterPref, JsonSerializer.Serialize(preferences.RenderAdapterPreference)),
            (KeyAutoCpuFallback, JsonSerializer.Serialize(preferences.AutoCpuEncoderFallback)),
            (KeyAutosaveIntervalSec, JsonSerializer.Serialize(preferences.AutosaveIntervalSeconds)),
            (KeyPreviewQualityDefault, JsonSerializer.Serialize(preferences.PreviewQualityDefault.ToString())),
            (KeyPcmLruBytes, JsonSerializer.Serialize(preferences.PcmLruBytes)),
            (KeySpectrumLruBytes, JsonSerializer.Serialize(preferences.SpectrumLruBytes)),
            (KeyDiskCacheCapBytes, JsonSerializer.Serialize(preferences.DiskCacheCapBytes)),
            (KeyCheckpointIntervalSec, JsonSerializer.Serialize(preferences.CheckpointIntervalSeconds)),
            (KeyShortcutOverridesJson, JsonSerializer.Serialize(preferences.ShortcutOverridesJson)),
            (KeyDefaultProjectsRoot, JsonSerializer.Serialize(preferences.DefaultProjectsRoot))
        ];

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        foreach ((string key, string valueJson) in entries)
        {
            await UpsertKeyAsync(conn, tx, key, valueJson, nowUtc, ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<string?> GetRawAsync(string key, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value_json FROM app_preferences WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        object? result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result as string;
    }

    public async Task SetRawAsync(string key, string valueJson, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(valueJson);

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await UpsertKeyAsync(conn, tx, key, valueJson, DateTimeOffset.UtcNow.ToString("O"), ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private static async Task UpsertKeyAsync(
        SqliteConnection conn,
        SqliteTransaction tx,
        string key,
        string valueJson,
        string nowUtc,
        CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO app_preferences (key, value_json, updated_at_utc)
            VALUES ($key, $val, $now)
            ON CONFLICT(key) DO UPDATE SET
                value_json = excluded.value_json,
                updated_at_utc = excluded.updated_at_utc;
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$val", valueJson);
        cmd.Parameters.AddWithValue("$now", nowUtc);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static TEnum ParseEnum<TEnum>(Dictionary<string, string> raw, string key, TEnum fallback)
        where TEnum : struct, Enum
    {
        if (!raw.TryGetValue(key, out string? json))
        {
            return fallback;
        }

        try
        {
            string? text = JsonSerializer.Deserialize<string>(json);
            return Enum.TryParse<TEnum>(text, ignoreCase: true, out TEnum parsed) ? parsed : fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
    }

    private static string? ParseString(Dictionary<string, string> raw, string key, string? fallback)
    {
        if (!raw.TryGetValue(key, out string? json))
        {
            return fallback;
        }

        try
        {
            return JsonSerializer.Deserialize<string?>(json);
        }
        catch (JsonException)
        {
            return fallback;
        }
    }

    private static T ParseValue<T>(Dictionary<string, string> raw, string key, T fallback)
    {
        if (!raw.TryGetValue(key, out string? json))
        {
            return fallback;
        }

        try
        {
            T? value = JsonSerializer.Deserialize<T>(json);
            return value is not null ? value : fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
    }
}
