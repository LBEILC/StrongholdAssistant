using System.Text.Json;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Placement;

namespace StrongholdAssistant.Host;

public sealed partial class HostApi
{
    private CancellationTokenSource? _previewStop;

    // 在 _placementGate 内核对。手动识别后经济读数可能滞后，但已经进入下一回合时不能继续用旧棋盘。
    private PlacementResult? PreviewBase(FieldState? field)
    {
        if (field == null || !ReferenceEquals(field, _placementField) || !_placementReady
            || field.UpdatedAt != _placement?.BasedOn || Match.Economy?.Round > field.Round
            || StoppingSource || _sources is { State.Status: not "ready" }) return null;
        return _placement;
    }

    private static FieldCell? PreviewCell(JsonElement move, string name)
    {
        // 格坐标可以为 0，缺失时不能用反序列化的默认值代替。
        if (move.ValueKind != JsonValueKind.Object || !move.TryGetProperty(name, out var cell)
            || cell.ValueKind != JsonValueKind.Object
            || !cell.TryGetProperty("zone", out var zone) || zone.ValueKind != JsonValueKind.String
            || !cell.TryGetProperty("col", out var col) || col.ValueKind != JsonValueKind.Number || !col.TryGetInt32(out int x)
            || !cell.TryGetProperty("row", out var row) || row.ValueKind != JsonValueKind.Number || !row.TryGetInt32(out int y))
            return null;
        return new(zone.GetString()!, x, y);
    }

    private async Task<PlacementPreview> PreviewPlacementAsync(JsonElement[] args)
    {
        const string invalid = "推演参数无效";
        const string expired = "局面已更新，请重新推演";
        if (args is not [{ ValueKind: JsonValueKind.Object } request]
            || !request.TryGetProperty("basedOn", out var at) || at.ValueKind != JsonValueKind.String
            || !request.TryGetProperty("computedAt", out var computed) || computed.ValueKind != JsonValueKind.String
            || !request.TryGetProperty("moves", out var moves) || moves.ValueKind != JsonValueKind.Array)
            return PlacementPreview.Failed(invalid);

        var field = Field;
        PlacementResult plan;
        using var stop = new CancellationTokenSource();
        lock (_placementGate)
        {
            if (PreviewBase(field) is not { } ready || ready.BasedOn != at.GetString() || ready.ComputedAt != computed.GetString())
                return PlacementPreview.Failed(expired);
            plan = ready;
            _previewStop?.Cancel();
            _previewStop = stop;
        }
        try
        {
            if (moves.GetArrayLength() > plan.Moves.Length) return PlacementPreview.Failed(invalid);
            var edits = new List<PlacementEdit>();
            foreach (var item in moves.EnumerateArray())
            {
                if (PreviewCell(item, "from") is not { } from || PreviewCell(item, "to") is not { } to
                    || !item.TryGetProperty("facing", out var facing) || facing.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
                    return PlacementPreview.Failed(invalid);
                edits.Add(new(from, to, facing.GetString()));
            }
            var result = await Task.Run(() => _placementAdapter.Preview(plan, edits, stop.Token), stop.Token);
            // 计算结束到窗口线程恢复之间，可能已经切源、重算或收到下一次拖动。
            var latest = Field;
            lock (_placementGate)
                return stop.IsCancellationRequested || !ReferenceEquals(plan, PreviewBase(latest))
                    ? PlacementPreview.Failed(expired) : result;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return PlacementPreview.Failed(expired);
        }
        finally
        {
            lock (_placementGate)
                if (_previewStop == stop) _previewStop = null;
        }
    }
}
