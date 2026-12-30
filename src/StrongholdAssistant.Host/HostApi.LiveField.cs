using System.Text.Json;
using ASPAssistant.Core.Models;

namespace StrongholdAssistant.Host;

public sealed partial class HostApi
{
    private FieldState? _liveField;
    private string? _liveFieldSignature;
    private readonly Dictionary<string, string> _liveOperators = [];
    private readonly Dictionary<string, string> _liveEquipment = [];
    private Lazy<HashSet<string>> _liveRanged = null!;

    private void InitializeLiveField(string directory)
    {
        foreach (var op in Catalog.GetProperty("operators").EnumerateArray())
            if (op.TryGetProperty("charId", out var id) && id.GetString() is { } charId)
                _liveOperators[charId] = op.GetProperty("name").GetString()!;
        foreach (var item in Catalog.GetProperty("equipment").EnumerateArray())
        {
            var name = item.GetProperty("name").GetString()!;
            if (item.TryGetProperty("itemId", out var key) && key.GetString() is { } itemId)
                _liveEquipment[itemId] = name;
            if (item.TryGetProperty("itemAliases", out var aliases))
                foreach (var id in aliases.EnumerateArray()) _liveEquipment[id.GetString()!] = name;
        }

        // 站位计算器会保留初始站位。遇到高台时也要按它的职业资料检查起点。
        _liveRanged = new(() =>
        {
            var path = Path.Combine(directory, "operator_profiles.json");
            if (!File.Exists(path)) return [];
            using var profiles = JsonDocument.Parse(File.ReadAllBytes(path));
            return profiles.RootElement.GetProperty("operators").EnumerateObject()
                .Where(p => p.Value.GetProperty("position").GetString() == "远程").Select(p => p.Name).ToHashSet();
        });
    }

    private string? LiveEquipmentName(string chessId) => _liveEquipment.GetValueOrDefault(chessId);

    private string? LiveOperatorName(string? charId, string chessId)
    {
        // 同一棋子编号在不同版本和自选编队里可能对应不同人，只认本席实报的角色编号。
        if (charId == null) return null;
        if (charId is "char_1001_amiya2" or "char_1037_amiya3") charId = "char_002_amiya";
        return _liveOperators.GetValueOrDefault(charId);
    }

    private FieldEquipment[]? LiveEquipment(ReplayPiece[] items)
    {
        var equipment = new FieldEquipment[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            if (LiveEquipmentName(items[i].ChessId) is not { } name) return null;
            equipment[i] = new(name, items[i].Elite);
        }
        return equipment;
    }

    private FieldState ProjectLiveField(ReplayFrame frame, FieldState? previous)
    {
        var at = frame.At ?? DateTimeOffset.UtcNow.ToString("O");
        var cells = Board()?.Cells;
        var units = new List<FieldUnit>();
        var owned = new HashSet<string>();
        void Add(ReplayUnit piece, int? col)
        {
            var name = LiveOperatorName(piece.CharId, piece.ChessId);
            if (name != null) owned.Add(name);
            // 溢出仍属本席，不能给它编一个可见位置。地形冲突时也只保留持有关系。
            if (col == null) return;
            if (piece.Zone == "board" && cells != null)
            {
                char tile = cells[piece.Row][col.Value + 2];
                if (tile is not ('G' or 'T' or 'H') || tile == 'H' && name != null && !_liveRanged.Value.Contains(name))
                    return;
            }
            // ValidInventory 已按棋子编号校验阶数，自选槽不能用干员目录的默认阶数。
            int tier = piece.Tier ?? piece.ChessId["chess_char_".Length] - '0';
            units.Add(new(piece.Zone, col.Value, piece.Row, tier, name, name == null ? null : "passive")
            {
                Elite = piece.Elite, Equipment = LiveEquipment(piece.Equipment), Facing = (piece as ReplayBoardUnit)?.Facing
            });
        }

        foreach (var unit in (frame.Bench?.Units ?? []).OrderBy(u => u.Col ?? int.MaxValue)) Add(unit, unit.Col);
        foreach (var unit in (frame.Board ?? []).OrderBy(u => u.Row).ThenBy(u => u.Col)) Add(unit, unit.Col);
        // 只延续仍持有的记录。快照无法区分合成、售出和缺报，也不能把商店货架当成已买。
        var roster = (previous?.Roster ?? []).Where(r => owned.Remove(r.Operator)).ToList();
        roster.AddRange(owned.Select(name => new FieldRosterEntry(name, "passive", at, false)));
        return new(frame.MapId, frame.Round, at, units.ToArray(), [])
        {
            Roster = roster.ToArray(),
            BenchItems = frame.Bench?.Items.Where(i => i.Col != null).OrderBy(i => i.Col)
                .Select(i => new FieldBenchItem(i.Col!.Value, LiveEquipmentName(i.ChessId))).ToArray()
        };
    }

    private bool CanPlaceLiveField(FieldState field, MatchInfo match)
    {
        // 计算器会跳过未知干员，不能因此让它把仍有人占用的棋盘格当成空位。
        return match.Mode != null && match.Replay is { Board: { } board, Bench: not null } frame
            && frame.Round == field.Round && frame.MapId == field.MapId
            && field.Units.Count(u => u.Zone == "board" && u.Operator != null) == board.Length
            && _placementAdapter.GetCells(field.MapId!, _boardRouteStore.IsBossRound(field.Round!.Value, match.Solo, match.Mode.Id)) != null;
    }

    // ApplyFrame 已按订阅、局号和帧序过滤。切到截图时来源已变，仍需撤下上一份旁路结果。
    private void ApplyLiveField(ReplayFrame? frame, bool newMatch)
    {
        if (!LiveMatchSource && _liveField == null) return;
        var field = LiveMatchSource && frame != null && (frame.Board != null || frame.Bench != null)
            ? ProjectLiveField(frame, newMatch ? null : _liveField) : null;
        var signature = field == null ? null : JsonSerializer.Serialize(field with { UpdatedAt = "" }, JsonOptions);
        if (signature == _liveFieldSignature && (!newMatch || field == null)) return;
        _liveFieldSignature = signature;
        lock (_fieldGate) _liveField = field;
        if (newMatch || field == null) ResetPlacement(force: false);
        if (field == null) PublishFieldCleared();
        else Changed?.Invoke("field", field);
    }
}
