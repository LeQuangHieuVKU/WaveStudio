using System.Globalization;
using Microsoft.Data.Sqlite;
using WaveStudio.Core.Abstractions;

namespace WaveStudio.Storage.Sqlite;

public sealed class WorkspaceLayoutRepository(SqliteDatabase database) : IWorkspaceLayoutRepository
{
    private readonly SqliteDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<WorkspaceLayoutState> LoadAsync(string layoutId = "default", CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(layoutId);

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT layout_id, left_panel_width, right_panel_width, timeline_height,
                   left_panel_collapsed, right_panel_collapsed, timeline_collapsed,
                   left_active_tab, window_width, window_height, window_left, window_top,
                   is_maximized, updated_at_utc,
                   is_keyframe_timeline_expanded, keyframe_timeline_height
            FROM workspace_layouts
            WHERE layout_id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", layoutId);

        await using SqliteDataReader r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false))
        {
            return WorkspaceLayoutState.CreateDefault(layoutId);
        }

        return new WorkspaceLayoutState(
            LayoutId: r.GetString(0),
            LeftPanelWidth: r.GetDouble(1),
            RightPanelWidth: r.GetDouble(2),
            TimelineHeight: r.GetDouble(3),
            LeftPanelCollapsed: r.GetInt32(4) != 0,
            RightPanelCollapsed: r.GetInt32(5) != 0,
            TimelineCollapsed: r.GetInt32(6) != 0,
            LeftActiveTab: r.GetString(7),
            WindowWidth: r.IsDBNull(8) ? null : r.GetDouble(8),
            WindowHeight: r.IsDBNull(9) ? null : r.GetDouble(9),
            WindowLeft: r.IsDBNull(10) ? null : r.GetDouble(10),
            WindowTop: r.IsDBNull(11) ? null : r.GetDouble(11),
            IsMaximized: r.GetInt32(12) != 0,
            UpdatedAtUtc: DateTimeOffset.Parse(r.GetString(13), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            IsKeyframeTimelineExpanded: !r.IsDBNull(14) && r.GetInt32(14) != 0,
            KeyframeTimelineHeight: r.IsDBNull(15) ? 200.0 : r.GetDouble(15));
    }

    public async Task SaveAsync(WorkspaceLayoutState state, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(state);

        DateTimeOffset updated = state.UpdatedAtUtc == default ? DateTimeOffset.UtcNow : state.UpdatedAtUtc.ToUniversalTime();

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO workspace_layouts (
                layout_id, left_panel_width, right_panel_width, timeline_height,
                left_panel_collapsed, right_panel_collapsed, timeline_collapsed,
                left_active_tab, window_width, window_height, window_left, window_top,
                is_maximized, is_keyframe_timeline_expanded, keyframe_timeline_height, updated_at_utc
            ) VALUES (
                $id, $leftW, $rightW, $timeH,
                $leftCol, $rightCol, $timeCol,
                $tab, $winW, $winH, $winL, $winT,
                $max, $kfExp, $kfH, $updated
            )
            ON CONFLICT(layout_id) DO UPDATE SET
                left_panel_width = excluded.left_panel_width,
                right_panel_width = excluded.right_panel_width,
                timeline_height = excluded.timeline_height,
                left_panel_collapsed = excluded.left_panel_collapsed,
                right_panel_collapsed = excluded.right_panel_collapsed,
                timeline_collapsed = excluded.timeline_collapsed,
                left_active_tab = excluded.left_active_tab,
                window_width = excluded.window_width,
                window_height = excluded.window_height,
                window_left = excluded.window_left,
                window_top = excluded.window_top,
                is_maximized = excluded.is_maximized,
                is_keyframe_timeline_expanded = excluded.is_keyframe_timeline_expanded,
                keyframe_timeline_height = excluded.keyframe_timeline_height,
                updated_at_utc = excluded.updated_at_utc;
            """;
        cmd.Parameters.AddWithValue("$id", state.LayoutId);
        cmd.Parameters.AddWithValue("$leftW", state.LeftPanelWidth);
        cmd.Parameters.AddWithValue("$rightW", state.RightPanelWidth);
        cmd.Parameters.AddWithValue("$timeH", state.TimelineHeight);
        cmd.Parameters.AddWithValue("$leftCol", state.LeftPanelCollapsed ? 1 : 0);
        cmd.Parameters.AddWithValue("$rightCol", state.RightPanelCollapsed ? 1 : 0);
        cmd.Parameters.AddWithValue("$timeCol", state.TimelineCollapsed ? 1 : 0);
        cmd.Parameters.AddWithValue("$tab", string.IsNullOrWhiteSpace(state.LeftActiveTab) ? "Assets" : state.LeftActiveTab);
        cmd.Parameters.AddWithValue("$winW", (object?)state.WindowWidth ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$winH", (object?)state.WindowHeight ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$winL", (object?)state.WindowLeft ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$winT", (object?)state.WindowTop ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$max", state.IsMaximized ? 1 : 0);
        cmd.Parameters.AddWithValue("$kfExp", state.IsKeyframeTimelineExpanded ? 1 : 0);
        cmd.Parameters.AddWithValue("$kfH", state.KeyframeTimelineHeight);
        cmd.Parameters.AddWithValue("$updated", updated.ToString("O"));

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<WorkspaceLayoutState> ResetAsync(string layoutId = "default", CancellationToken ct = default)
    {
        WorkspaceLayoutState defaults = WorkspaceLayoutState.CreateDefault(layoutId);
        await SaveAsync(defaults, ct).ConfigureAwait(false);
        return defaults;
    }
}
