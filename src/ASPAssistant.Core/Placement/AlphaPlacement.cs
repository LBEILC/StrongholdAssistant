using System.Text.Json;
using System.Text.Json.Serialization;
using ASPAssistant.Core.Services;

namespace ASPAssistant.Core.Placement;

/// <summary>把当前场上副本送入内置站位生成器。对局版本和权重由调用方核对，评分仍由规划器负责。</summary>
public static class AlphaPlacement
{
    // AlphaArk v0.3.1 engine/src/teach.rs 的 state_of 和 gen.rs 的 respond(mode b)。
    // 模型以左下为原点，向上增行。首领战仍在同一块部署板上摆人，仅敌人路线换到下方场地。
    private const string Season = "act3autochess/V3_1_1";
    private static string Tile(BoardCell cell) => $"{12 - cell.Row},{cell.Col + 3}";

    // 与 PlacementPlanner.BoardInfo.Bombarded 一致。起点可能在炮击区，终点不可留在那里。
    private static bool Bombarded(GarrisonMap map, BoardCell cell) =>
        map.Id == "m10" && cell.Col is >= 2 and <= 4 && cell.Row is 2 or 3;

    private sealed record Slot(string Name, int Tier, int Order, string[] Bonds);
    private sealed record SeasonSlots(string Season, Slot[] Slots);
    private sealed record Equipment(string ItemId, string[]? ItemAliases);
    private sealed record Character(string CharId);
    private sealed record Codex(Dictionary<string, Equipment> Equipment, Dictionary<string, Character> Operators);
    private sealed record Bond(string Id, string ProductId, string Name, int[] Thresholds, bool CountsHand);
    private sealed record Mode(string[] Disabled);
    private sealed record Rules(Bond[] Covenants, Dictionary<string, Mode> Modes);
    private sealed record Battle(string? BossId);
    private sealed record Schedule(Dictionary<string, Dictionary<int, Battle[]>> Battles, Dictionary<string, string> BossIds);
    private sealed record Catalog(Dictionary<string, Slot> Slots, Dictionary<string, Equipment> Equipment,
        Rules Rules, Schedule Schedule, Dictionary<string, string> Enemies);
    private static readonly Lazy<Catalog?> Data = new(Load);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static Catalog? Load()
    {
        T Read<T>(string path) => JsonSerializer.Deserialize<T>(
            File.ReadAllBytes(Path.Combine(PackageLayout.Root, "data", path)), Json)!;
        try
        {
            // 本季常规槽的阶数、次序与 V3_1_1 棋子号逐项核对过。自选槽没有编队序号，不能由名字反推。
            var source = Read<SeasonSlots>("prototypes.json");
            if (source is not { Season: Season, Slots.Length: > 0 }) return null;
            var slots = source.Slots.ToDictionary(s => s.Name);
            var codex = Read<Codex>("codex_extra.json");
            // 两个非商店槽在产品图鉴中采用别名，必须核对角色编号。
            if (codex.Operators.GetValueOrDefault(PithIdentity.Gift)?.CharId == "char_616_pithst")
                slots[PithIdentity.Gift] = new(PithIdentity.Gift, 3, 22, ["maniShip"]);
            if (codex.Operators.GetValueOrDefault("暴躁铁皮")?.CharId == "char_618_acrbot")
                slots["暴躁铁皮"] = new("暴躁铁皮", 5, 22, ["emptyShip"]);

            // 只复用已核对的盟约阈值和模式禁用表。商店模型的干员编号属于旧版。
            var rules = Read<Rules>("models/garrison-sp3/catalog.json");
            var enemies = Read<EnemyNameCatalog.Entry[]>("enemies.json").GroupBy(e => e.Name)
                .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single().Id);
            return new(slots, codex.Equipment, rules, Read<Schedule>("garrison_routes.json"), enemies);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static IReadOnlyDictionary<string, (BoardCell Cell, Facing Facing)>? Suggest(
        PlacementInput input, GarrisonMap map, IReadOnlyList<PlacementCandidate> pool,
        PlacementOptions options, Func<string, string?> predict)
    {
        if (options.Start is not { Count: > 0 and <= 24 } start || start.Count > options.FieldCount
            || input.Field.MapId != map.Id || !EnemyRouteStore.MapIds.ContainsKey(map.Id)
            || input.Round is not (>= 1 and <= 15) || options.Round is { } r && r != input.Round
            || options.Routes is { } routes && (routes.MapId != map.Id || routes.Round != input.Round)
            || options.FieldPins.Any(k => !start.ContainsKey(k)) || options.Pins.Keys.Any(k => !start.ContainsKey(k))
            || options.BenchPins.Any(start.ContainsKey) || input.Mode is not { } mode || Data.Value is not { } data)
            return null;

        if (!mode.StartsWith(input.Solo ? "mode_single_" : "mode_multi_", StringComparison.Ordinal)
            || !data.Schedule.Battles.TryGetValue(mode, out var rounds)
            || !rounds.TryGetValue(input.Round.Value, out var battles))
            return null;
        // 同一个敌人编号在最终攻势和隐藏核心对应不同首领编号。普通回合只使用本局已知的最终攻势首领。
        bool boss = battles[0].BossId != null;
        var bossPool = boss ? battles : rounds.Where(p => p.Value[0].BossId != null).MinBy(p => p.Key).Value;
        var bossId = bossPool.FirstOrDefault(b => data.Schedule.BossIds[b.BossId!] == input.BossId)?.BossId;
        if (bossId == null && (boss || input.BossId != null)) return null;

        var occupied = options.OccupiedCells.ToHashSet();
        occupied.UnionWith(options.FixedSummons.Select(s => s.Cell));
        occupied.UnionWith((input.Field.Summons ?? []).Where(s => s.Zone == "board").Select(s => new BoardCell(s.Col, s.Row)));
        var origins = start.Values.Select(p => p.Cell).ToHashSet();
        if (origins.Count != start.Count) return null;
        var tiles = map.AllCells().Where(t => t.Cell is { Col: >= 0 and <= 6, Row: >= 0 and <= 3 }
            && GarrisonMap.CanDeploy(t.Type, false) && !occupied.Contains(t.Cell)
            && (!Bombarded(map, t.Cell) || origins.Contains(t.Cell))).ToDictionary(t => Tile(t.Cell), t => t.Cell);
        var deployMap = tiles.Select(t => new[] { t.Key, map.At(t.Value) == BoardCellType.High ? "ranged" : "melee" });

        // 副本编号由适配器分配（整备区也占编号）。以起点关联原始装备，不按同名或回包次序匹配。
        var board = input.Field.Units.Where(u => u.Zone == "board").ToArray();
        if (board.Length != start.Count) return null;
        var byKey = new Dictionary<string, PlacementCandidate>();
        foreach (var c in pool)
            if (!byKey.TryAdd(c.Key, c)) return null;

        var units = new List<PlacementCandidate>();
        var pieces = new List<object>();
        foreach (var (key, (cell, facing)) in start.OrderBy(p => p.Value.Cell.Row).ThenBy(p => p.Value.Cell.Col))
        {
            var unit = board.FirstOrDefault(u => u.Col == cell.Col && u.Row == cell.Row);
            if (!byKey.TryGetValue(key, out var c) || c.Copy < 0 || c.Profile?.Position is not ("近战" or "远程")
                || unit == null || unit.Operator != c.Name || unit.Status is not ("sure" or "auto" or null)
                || unit.Elite != c.IsElite || !data.Slots.TryGetValue(c.Name, out var slot)
                || !Enum.IsDefined(facing) || !tiles.ContainsKey(Tile(cell)) || !GarrisonMap.CanDeploy(map.At(cell), c.Profile.IsMelee))
                return null;

            var items = new List<string?>();
            foreach (var item in unit.Equipment ?? [])
            {
                var rule = data.Equipment.GetValueOrDefault(item.Name);
                // 项数是独立特征。品质不明时给空槽值，不伪造会影响叠层的装备编号。
                items.Add(item.Elite switch
                {
                    true => rule?.ItemAliases is [var elite] ? elite : null,
                    false => rule?.ItemId,
                    null => null
                });
            }
            units.Add(c);
            pieces.Add(new
            {
                uid = units.Count, id = $"chess_char_{slot.Tier}_{slot.Order:00}_{(c.IsElite ? 'b' : 'a')}",
                e = c.IsElite ? 1 : 0, t = slot.Tier, it = items, at = Tile(cell), d = facing.ToString().ToUpperInvariant(),
                kind = options.Pins.TryGetValue(key, out var pin) && pin == new PlacementPin(cell, facing) ? "chess" : null
            });
        }

        var bonds = Bonds(input, options, data, units, data.Rules.Modes.GetValueOrDefault(mode)?.Disabled ?? []);
        var state = new
        {
            round = input.Round, boss, hidden = input.Round == 15, stage = "act3autochess_" + map.Id, bossId,
            lp = input.Hp, lvl = input.Level,
            pieces, deployMap, bonds, actLayers = bonds.Values.Where(v => v[1] > 0).Sum(v => v[2]),
            wave = Wave(options, data, boss)
        };
        var reply = predict(JsonSerializer.Serialize(new { mode = "b", state }, Json));
        if (reply == null || Parse(reply, units, map, tiles, options) is not { } plan) return null;
        return SummonsInRange(input, options, units, plan) ? plan : null;
    }

    // gen.rs 的 tok_inside 六种召唤物留在原格。机动盾牌限四邻格，其余须在主人常态范围内。
    private static bool SummonsInRange(PlacementInput input, PlacementOptions options, List<PlacementCandidate> units,
        IReadOnlyDictionary<string, (BoardCell Cell, Facing Facing)> plan)
    {
        var summons = (input.Field.Summons ?? []).Where(s => s.Zone == "board")
            .Select(s => (Name: (string?)s.Name, Cell: new BoardCell(s.Col, s.Row)))
            .Concat(options.FixedSummons.Select(s => (Name: s.FixedSummonName, s.Cell))).Distinct();
        foreach (var (name, cell) in summons)
        {
            var owner = name switch
            {
                "狼群" => "伺夜", "流形" => "缪尔赛思", "机动盾牌" => "涤火杰西卡",
                "樱桃三号" => "渡桥", "重构体" => "Mon3tr", "指挥中心" => "可露希尔", _ => null
            };
            if (owner == null) continue;
            // 棋盘只提供主人名，不能在同名副本间自行转移召唤物。
            var owners = units.Where(c => c.Name == owner).ToArray();
            if (owners.Length != 1) return false;
            var c = owners[0];
            var (origin, facing) = plan[c.Key];
            int col = cell.Col - origin.Col, row = cell.Row - origin.Row;
            if (name == "机动盾牌" ? Math.Abs(col) + Math.Abs(row) != 1
                : c.Profile!.RangeFor(c.IsElite)?.Offsets(facing).Contains((col, row)) != true) return false;
        }
        return true;
    }

    // 与本季的 compute_bonds 对齐。普通盟约按不同角色计数，绝技数精锐副本，助力高档区分形态。
    private static Dictionary<string, int[]> Bonds(PlacementInput input, PlacementOptions options, Catalog data,
        List<PlacementCandidate> units, string[] disabled)
    {
        var values = new Dictionary<string, int[]>();
        var hand = input.Field.Units.Where(u => u.Zone == "bench" && u.Status is "sure" or "auto" && u.Operator != null)
            .Select(u => data.Slots.GetValueOrDefault(u.Operator!)).OfType<Slot>();
        bool harmony = units.Any(c => data.Slots[c.Name].Bonds.Contains("maniShip"));
        foreach (var bond in data.Rules.Covenants)
        {
            if (disabled.Contains(bond.Id)) continue;
            var members = units.Where(c => data.Slots[c.Name].Bonds.Contains(bond.Id) || c.Transforms.Contains(bond.Name)).ToArray();
            IEnumerable<string> names = members.Select(c => c.Name);
            if (bond.CountsHand) names = names.Concat(hand.Where(s => s.Bonds.Contains(bond.Id)).Select(s => s.Name));
            int count = bond.Id == "suntShip" ? units.Count(c => c.IsElite) : names.Distinct().Count();
            // 本季只有十个主盟约使用 3/6 人阈值，调和只补已有成员的主盟约。
            if (harmony && count > 0 && bond.Thresholds is [3, 6]) count++;
            int layers = options.CovenantLayers.TryGetValue(bond.Name, out int known) ? known
                : input.CovenantBar?.FirstOrDefault(b => b.Id == bond.ProductId)?.Layers ?? 0;
            if (count == 0 && layers == 0) continue;
            int tier = bond.Thresholds.Count(n => n <= count);
            if (bond.Id == "soloShip" && count > 1) tier = 0;
            if (bond.Id == "deputShip" && tier > 0)
            {
                int variants = members.DistinctBy(c => (c.Name, c.IsElite)).Count();
                tier = bond.Thresholds.Count(n => n <= variants);
            }
            values[bond.Id] = [count, tier, layers];
        }
        return values;
    }

    private static object Wave(PlacementOptions options, Catalog data, bool boss)
    {
        int[] Point(RoutePoint p) => [(boss ? 5 : 12) - (int)Math.Floor(p.Row), 3 + (int)Math.Floor(p.Col)];
        var routes = (options.Routes?.Routes ?? []).Where(r => r.Segments.Count > 0 &&
                r.Segments[0].Count > 0 && r.Segments[^1].Count > 0)
            .Select(r => new { m = r.Flying ? "FLY" : "WALK", s = Point(r.Segments[0][0]), e = Point(r.Segments[^1][^1]) });
        // 多个怪组是互斥备选。同名异种或未确定本波时不给模型编造敌人数。
        var enemies = new Dictionary<string, int>();
        if (options.Streams is [var stream])
            foreach (var spawn in stream.Spawns)
                if (data.Enemies.TryGetValue(spawn.Profile.Name, out var id))
                    enemies[id] = enemies.GetValueOrDefault(id) + 1;
        return new { enemies, routes };
    }

    private sealed record Reply(string Mode, string Src, int? Illegal, JsonElement Fallback, JsonElement Plan);

    private static IReadOnlyDictionary<string, (BoardCell Cell, Facing Facing)>? Parse(string json,
        List<PlacementCandidate> units, GarrisonMap map, Dictionary<string, BoardCell> tiles, PlacementOptions options)
    {
        try
        {
            var reply = JsonSerializer.Deserialize<Reply>(json, Json);
            if (reply is not { Mode: "b", Src: "greedy", Illegal: 0, Fallback.ValueKind: JsonValueKind.Null,
                    Plan.ValueKind: JsonValueKind.Array } || reply.Plan.GetArrayLength() != units.Count)
                return null;

            var result = new Dictionary<string, (BoardCell Cell, Facing Facing)>();
            var taken = new HashSet<BoardCell>();
            foreach (var row in reply.Plan.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != 3
                    || row[0].ValueKind != JsonValueKind.Number || !row[0].TryGetInt32(out int uid)
                    || uid < 1 || uid > units.Count || row[1].ValueKind != JsonValueKind.String
                    || !tiles.TryGetValue(row[1].GetString()!, out var cell) || !taken.Add(cell) || Bombarded(map, cell)
                    || row[2].ValueKind != JsonValueKind.String) return null;
                var unit = units[uid - 1];
                Facing? facing = row[2].GetString() switch
                {
                    "RIGHT" => Facing.Right, "DOWN" => Facing.Down, "LEFT" => Facing.Left, "UP" => Facing.Up, _ => null
                };
                if (facing == null || !GarrisonMap.CanDeploy(map.At(cell), unit.Profile!.IsMelee)
                    || options.Pins.TryGetValue(unit.Key, out var pin) && pin != new PlacementPin(cell, facing.Value)
                    || !result.TryAdd(unit.Key, (cell, facing.Value))) return null;
            }
            return result;
        }
        // 残缺的 UTF-16 转义在 JsonElement.GetString 时才会被拒绝。
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
