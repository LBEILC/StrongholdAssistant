using System.Text.Json;
using System.Text.Json.Serialization;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Services;

namespace StrongholdAssistant.Host;

// 离线与实时共用业务快照。全队波次不能进入本席站位、敌人列表或手动补录。
internal sealed record ReplayFrame(string Status, long MatchId = 0, long Sequence = 0, int? Round = null,
    string? Version = null, string? At = null, GameModeInfo? Mode = null, string? MapId = null,
    string[][]? BanOptions = null, string[]? Bans = null, RoundEnemies? LocalEnemies = null,
    RoundEnemies? TeamEnemies = null, CovenantBarItem[]? Layers = null,
    ReplayBoardUnit[]? Board = null, ReplayBench? Bench = null, ReplayShop? Shop = null,
    string? Phase = null, int? Hp = null, ReplayFunds? Funds = null, string? StrategyId = null,
    string? BossId = null, string? HiddenBossId = null, string[]? EnemyTypes = null, string[]? BannedOperators = null,
    AdaptReading? Decision = null)
{
    // 只在宿主内传递，不能由输入快照指定。
    internal BattleStage? FailureStage { get; init; }
}

internal sealed record ReplayFunds([property: JsonRequired] int Money, [property: JsonRequired] int Level,
    int? UpgradeCost, int? StartMoney);

public sealed partial class HostApi
{
    private sealed record Opening(string ModeId, string MapId);
    private sealed record EnemyItem(string Id, string Name, int? Count);
    private sealed record Wave(string Scope, EnemyItem[] Items);
    private sealed record Layer(string Id, int? Layers);
    private sealed record Activation(string Id, int? Level);
    private sealed record DecisionPool(string Family, string[] Ids);
    private sealed record LiveValues(string? Phase, int? Hp, ReplayFunds? Funds, string? StrategyId,
        string? BossId, string? HiddenBossId, string[]? EnemyTypes, string[]? BannedOperators, Activation[]? Levels, DecisionPool? Decision);
    private sealed record Evidence<T>(string Source, bool? Valid, string Confirmation, [property: JsonRequired] T? Value)
    {
        public T? Read(bool damage = false)
        {
            if (Source == "unknown" && Valid == false && Confirmation == "unknown" && Value is null) return default;
            if (Source != "passive" || Valid != true || Value is null ||
                !(Confirmation == "server" || damage && Confirmation == "reported")) throw new JsonException();
            return Value;
        }
    }

    private sealed record Fields(Evidence<Opening>? Opening, Evidence<string[][]>? BanOptions,
        Evidence<string[]>? Bans, Evidence<Wave>? Enemies, Evidence<Layer[]>? Layers, Evidence<long?>? Damage,
        Evidence<ReplayBoardUnit[]>? Board, Evidence<ReplayBench>? Bench, Evidence<ReplayShop>? Shop,
        Evidence<LiveValues>? Live);
    private sealed record Snapshot(long MatchId, string Mode, string Status, int? Round, string? GameVersion,
        long? Sequence, long? EventTime, Fields Fields, int? ErrorLine);
    private static readonly JsonSerializerOptions ReplayJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    // 重名成员会被反序列化器静默覆盖，不能允许后一项改写来源、确认状态或位置。
    private static bool UniqueMembers(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array) return value.EnumerateArray().All(UniqueMembers);
        if (value.ValueKind != JsonValueKind.Object) return true;
        var keys = new HashSet<string>();
        return value.EnumerateObject().All(p => keys.Add(p.Name) && UniqueMembers(p.Value));
    }

    internal ReplayFrame ReadReplay(string path)
    {
        try
        {
            var local = Path.GetFullPath(path);
            // 不接受网络共享、设备名、其他协议或备用数据流。
            if (!Path.IsPathFullyQualified(local) || !char.IsAsciiLetter(local[0]) || local[1] != ':'
                || local.AsSpan(2).Contains(':') || new DriveInfo(local).DriveType != DriveType.Fixed)
                return new("invalid");
            // 固定盘下的目录链接仍可能指向共享路径，按从根到文件的顺序检查。
            var current = local[..3];
            foreach (var part in local[3..].Split(Path.DirectorySeparatorChar))
            {
                current = Path.Combine(current, part);
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) return new("invalid");
            }
            using var file = File.OpenRead(local);
            if (file.Length > 256 * 1024) return new("invalid");
            using var document = JsonDocument.Parse(file);
            return ReadSnapshot(document);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new("disconnected"); }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
        { return new("invalid"); }
    }

    internal ReplayFrame ReadLiveSnapshot(string json)
    {
        try
        {
            if (json.Length > 256 * 1024) return new("invalid");
            using var document = JsonDocument.Parse(json);
            return ReadSnapshot(document, live: true);
        }
        catch (JsonException) { return new("invalid"); }
    }

    private ReplayFrame ReadSnapshot(JsonDocument document, bool live = false)
    {
        try
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !UniqueMembers(root)
                || !root.TryGetProperty("fields", out var entries) || entries.ValueKind != JsonValueKind.Object
                || entries.EnumerateObject().Any(p => p.Value.ValueKind != JsonValueKind.Object)) return new("invalid");
            var input = root.Deserialize<Snapshot>(ReplayJson);
            if (input is not { Mode: "passive", Fields: { } fields }) return new("invalid");
            if (live && (input.MatchId <= 0 || input.Sequence is not > 0 || input.ErrorLine != null))
                return new("invalid");
            var board = fields.Board?.Read();
            var bench = fields.Bench?.Read();
            var shop = fields.Shop?.Read();
            if ((board != null || bench != null || shop != null)
                && (input.Status != "ready" || input.Round == null || !ValidInventory(board, bench, shop)))
                return new("invalid");
            if (input.Status == "waiting")
                return new("waiting", input.MatchId, input.Sequence ?? 0);
            if (input.Status == "incompatible")
                return new("incompatible", input.MatchId, input.Sequence ?? 0) { FailureStage = BattleStage.GameVersion };
            if (input.Status is "invalid" or "disconnected")
                return new(input.Status, input.MatchId, input.Sequence ?? 0);
            if (input.Status != "ready" || input.MatchId <= 0 || input.Sequence is not > 0 ||
                input.EventTime is not (>= 0 and <= 253402300799999) || input.Round is <= 0 or > 15 ||
                input.ErrorLine is not null) return new("invalid");
            if (input.GameVersion is not ("V3_1" or "V3_1_1"))
                return new("incompatible", input.MatchId, input.Sequence.Value) { FailureStage = BattleStage.GameVersion };

            var at = DateTimeOffset.FromUnixTimeMilliseconds(input.EventTime.Value).ToString("O");
            GameModeInfo? mode = null;
            string? map = null;
            if (fields.Opening?.Read() is { } opening)
            {
                const string prefix = "act3autochess_";
                mode = _modes.FirstOrDefault(m => m.Id == opening.ModeId);
                if (mode is null || input.Round > _boardRouteStore.LastRound(false, mode.Id)
                    || opening.MapId?.StartsWith(prefix, StringComparison.Ordinal) != true)
                    return new("invalid");
                map = opening.MapId[prefix.Length..];
                if (!Catalog.GetProperty("maps").EnumerateArray().Any(m => m.GetProperty("id").GetString() == map))
                    return new("invalid");
            }

            bool Known(string[] ids) => ids is not null && ids.All(id => id != null && _names.ContainsKey(id))
                && ids.Distinct().Count() == ids.Length;
            var options = fields.BanOptions?.Read();
            var bans = fields.Bans?.Read();
            if (options != null && !options.All(Known) || bans != null && !Known(bans)) return new("invalid");

            var wave = fields.Enemies?.Read();
            var layers = fields.Layers?.Read();
            var damage = fields.Damage?.Read(damage: true);
            if (damage < 0 || input.Round is null && (wave != null || layers != null || damage != null))
                return new("invalid");
            if (layers != null && (layers.Any(l => l?.Layers is not >= 0) || !Known(layers.Select(l => l.Id).ToArray())))
                return new("invalid");
            RoundEnemies? enemies = null;
            if (wave != null)
            {
                if (wave.Scope is not ("team" or "local") || wave.Items is null) return new("invalid");
                var catalog = Catalog.GetProperty("enemies").EnumerateArray().ToDictionary(
                    e => e.GetProperty("id").GetString()!, e => e.GetProperty("name").GetString()!);
                if (wave.Items.Any(e => e?.Count is not > 0 || e.Id is null ||
                    !catalog.TryGetValue(e.Id, out var name) || name != e.Name)) return new("invalid");
                enemies = new(input.Round!.Value, at, wave.Items.DistinctBy(e => e.Name)
                    .Select(e => new RoundEnemy(e.Id, e.Name)).ToArray());
            }
            var frame = new ReplayFrame("ready", input.MatchId, input.Sequence.Value, input.Round, input.GameVersion, at, mode, map,
                options, bans, wave?.Scope == "local" ? enemies : null, wave?.Scope == "team" ? enemies : null,
                layers?.Select(l => new CovenantBarItem(l.Id, null, l.Layers, input.Round, at)).ToArray(), board, bench, shop);
            return live && fields.Live?.Read() is { } values ? ReadLiveValues(frame, values) : frame;
        }
        // JsonDocument 读取无效的 UTF-16 转义键名时抛出 InvalidOperationException。
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException or InvalidOperationException)
        { return new("invalid"); }
    }

    private ReplayFrame ReadLiveValues(ReplayFrame frame, LiveValues values)
    {
        bool Boss(string? id) => id == null || Catalog.GetProperty("bosses").EnumerateArray()
            .Any(b => b.GetProperty("id").GetString() == id);
        if (!Boss(values.BossId) || !Boss(values.HiddenBossId)
            || values.StrategyId != null && !_openingStrategies.Any(s => s.Id == values.StrategyId)
            || values.EnemyTypes is { } types && (types.Distinct().Count() != types.Length ||
                types.Any(t => !Catalog.GetProperty("enemyTypes").EnumerateArray().Any(e => e.GetProperty("code").GetString() == t)))
            || values.BannedOperators is { } names && (names.Distinct().Count() != names.Length ||
                names.Any(n => !_operators.Any(o => !o.Diy && o.Name == n)))) return new("invalid");
        if (frame.Round == null && (values.Phase != null || values.Hp != null || values.Funds != null || values.Levels != null)
            || values.Phase is not (null or "prep" or "battle" or "assist" or "waiting" or "result")
            || values.Hp is < 0 or > 50) return new("invalid");
        if (values.Funds is { } f && (f.Money is < 0 or > 255 || f.StartMoney is < 0 or > 255
            || f.Level is < 1 or > 6 || f.UpgradeCost is < 0 or > 255 || f.Level == 6 && f.UpgradeCost != null
            || frame.Shop is ReplayStockedShop s && (s.Money != f.Money || s.Level != f.Level || s.UpgradeCost != f.UpgradeCost)))
            return new("invalid");

        // 旧层数与本回合激活档位分别可缺。无叠层盟约也能报告激活，未知层数不补零。
        var layers = frame.Layers;
        if (values.Levels is { } levels)
        {
            var byId = (layers ?? []).ToDictionary(c => c.Id);
            var seen = new HashSet<string>();
            foreach (var item in levels)
            {
                if (item?.Level is not (>= 0 and <= 2) || item.Id == null || !_names.ContainsKey(item.Id) || !seen.Add(item.Id))
                    return new("invalid");
                byId[item.Id] = new(item.Id, item.Level, byId.GetValueOrDefault(item.Id)?.Layers, frame.Round, frame.At!);
            }
            layers = byId.Values.ToArray();
        }
        return frame with { Phase = values.Phase, Hp = values.Hp, Funds = values.Funds, StrategyId = values.StrategyId,
            BossId = values.BossId, HiddenBossId = values.HiddenBossId, EnemyTypes = values.EnemyTypes,
            BannedOperators = values.BannedOperators, Layers = layers,
            Decision = values.Phase == "prep" && frame.Shop is not ReplayStockedShop
                ? LiveDecision(values.Decision, frame.Mode) : null };
    }
}
