using System.Text.Json;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Services;

namespace StrongholdAssistant.Host;

public sealed partial class HostApi
{
    // 保存扫描器已有的休整期读数；取快照时无需访问游戏。
    private sealed record RestReading(EconomyReading Economy, (int Slot, string Name, int Price)[] Cards, int[] Empty)
    {
        public int[] Purchased { get; init; } = [];
    }
    private RestReading? _matchRest;
    private (int Round, int? Hp)? _matchHp;
    private (int? Round, int? Money)? _coveredHud;

    internal void CoverMatchHud(int? round = null, int? money = null)
    {
        lock (_fieldGate)
        {
            _matchRest = null;
            LeaveAdviceShop();
            _coveredHud = (round, money);
        }
    }

    private static MatchFact<string?> TextFact(string? value, string source = "read") =>
        MatchFact<string?>.Of(value, source);
    private static MatchFact<int?> NumberFact(int? value, string source = "read") =>
        MatchFact<int?>.Of(value, source);
    private static MatchFact<bool?> BoolFact(bool? value, string source = "read") =>
        MatchFact<bool?>.Of(value, source);
    private static MatchFact<T[]?> ListFact<T>(T[]? values, string source = "read") =>
        MatchFact<T[]?>.Of(values, source);

    private static string? Difficulty(string? id)
    {
        if (id == "mode_single_funny") return "FAST";
        if (id == "mode_training_2") return "TRAINING";
        if (id?.StartsWith("mode_multi_") == true) return id[11..].ToUpperInvariant();
        if (id?.StartsWith("mode_single_") != true || !int.TryParse(id[12..], out int level)) return null;
        return level switch { >= 1 and <= 4 => "FUNNY", >= 5 and <= 8 => "NORMAL",
            >= 9 and <= 14 => "HARD", >= 15 and <= 20 => "ABYSS", _ => null };
    }

    public MatchState GetMatchState()
    {
        var match = Match;
        FieldState? field;
        RestReading? rest;
        (int Round, int? Hp)? hp;
        (int? Round, int? Money)? covered;
        bool inferred;
        lock (_fieldGate)
        {
            field = Field;
            inferred = field != null && ReferenceEquals(field, _inferredState);
            rest = _matchRest;
            hp = _matchHp;
            covered = _coveredHud;
        }
        bool live = LiveMatchSource;
        var replay = live ? match.Replay : null;
        if (live) { covered = null; hp = null; rest = null; inferred = false; }
        var round = covered.HasValue ? covered.Value.Round : rest?.Economy.Round ?? match.Economy?.Round ?? match.Replay?.Round ?? field?.Round;
        if (field?.Round != round) field = null;
        if (rest?.Economy.Round != round) rest = null;
        var economy = !covered.HasValue && match.Economy?.Round == round ? match.Economy : null;
        var ops = Catalog.GetProperty("operators").EnumerateArray().ToDictionary(o => o.GetProperty("name").GetString()!);
        var items = Catalog.GetProperty("equipment").EnumerateArray().ToDictionary(o => o.GetProperty("name").GetString()!);
        MatchEntity Entity(string name, string source = "read")
        {
            bool op = ops.TryGetValue(name, out var row);
            if (!op) items.TryGetValue(name, out row);
            var id = row.ValueKind == JsonValueKind.Object && row.TryGetProperty(op ? "charId" : "itemId", out var key)
                ? key.GetString() : null;
            return new() { Id = TextFact(id, source), Name = TextFact(name, source) };
        }
        MatchUnit Unit(FieldUnit u)
        {
            string source = live ? "read" : u.Source switch { "manual" => "confirmed", "panel" => "read", _ => "inferred" };
            var op = u.Operator is not null && u.Status is "sure" or "auto" ? Entity(u.Operator, source) : null;
            var position = u.Source == "inferred" ? "inferred" : "read";
            return new() { Zone = TextFact(u.Zone, position), Col = NumberFact(u.Col, position), Row = NumberFact(u.Row, position),
                Operator = MatchFact<MatchEntity?>.Of(op, source), Tier = NumberFact(u.Tier, position), Elite = BoolFact(u.Elite),
                Equipment = ListFact(u.Equipment?.Select(e => new MatchEquipment { Id = Entity(e.Name).Id,
                    Name = TextFact(e.Name), Elite = BoolFact(e.Elite) }).ToArray()) };
        }
        var cards = new MatchState().Shop;
        foreach (int slot in rest?.Empty ?? []) cards[slot] = new() { Bought = BoolFact(true) };
        foreach (int slot in rest?.Purchased ?? []) cards[slot] = new() { Bought = BoolFact(true, "inferred") };
        foreach (var (slot, name, price) in rest?.Cards ?? [])
        {
            bool op = ops.TryGetValue(name, out var row);
            bool item = !op && items.TryGetValue(name, out row);
            int? tier = (op || item) ? row.GetProperty("tier").GetInt32() : null;
            if (op && row.GetProperty("diy").GetBoolean())
            {
                var tiers = match.CustomPicks?.Where(p => p.Value.Contains(name)).Select(p => p.Key).ToArray();
                tier = tiers is { Length: 1 } ? tiers[0] : null;
            }
            var card = new MatchCard { Card = MatchFact<MatchEntity?>.Of(Entity(name)),
                Kind = TextFact(op ? "operator" : item ? "equipment" : null, "inferred"),
                Tier = NumberFact(tier, "inferred"),
                Price = NumberFact(price > 0 ? price : null), Bought = BoolFact(false) };
            cards[slot] = card;
        }
        if (replay?.Shop is ReplayStockedShop shelf)
        {
            // 业务接口使用服务端原始序号。空格只表示没有商品，不能断言玩家买过。
            foreach (var offer in shelf.Offers)
            {
                string? name = LiveCardName(offer);
                int? tier = offer is ReplayOperatorOffer op ? op.Tier :
                    name != null && items.TryGetValue(name, out var item) ? item.GetProperty("tier").GetInt32() : null;
                cards[offer.Slot] = new MatchCard
                {
                    Card = MatchFact<MatchEntity?>.Of(name == null ? null : Entity(name)),
                    Kind = TextFact(offer is ReplayOperatorOffer ? "operator" : "equipment"),
                    Tier = NumberFact(tier), Price = NumberFact(offer.Price), Bought = BoolFact(false)
                };
            }
        }
        var kinds = Catalog.GetProperty("covenants").EnumerateArray().ToDictionary(
            c => c.GetProperty("id").GetString()!, c => c.GetProperty("kind").GetString());
        var selection = match.Source == "none" ? [] : match.Covenants.Where(c => c.SelectionSource != null).ToArray();
        var bar = match.CovenantBar.Where(c => c.Round == round && round.HasValue).ToDictionary(c => c.Id);
        var covenants = selection.Select(c => c.Id).Union(bar.Keys).Select(id =>
        {
            var ban = selection.FirstOrDefault(c => c.Id == id);
            var reading = bar.GetValueOrDefault(id);
            return new MatchCovenant { Id = TextFact(id), Kind = TextFact(kinds.GetValueOrDefault(id), "inferred"),
                Incomplete = BoolFact(ban?.Incomplete, ban?.SelectionSource ?? "read"),
                Level = NumberFact(reading?.Level), Layers = NumberFact(reading?.Layers) };
        }).ToArray();
        // 每件商品的锁定状态一致时才能推断货架状态。
        bool? frozen = replay?.Shop is ReplayStockedShop { State: "open", Offers: { Length: > 0 } offers }
            && offers.All(o => o.Locked == offers[0].Locked) ? offers[0].Locked : null;
        return new() { GameDataVersion = !ProjectingFrames ? TextFact(_gameDataVersion, "inferred") : TextFact(replay?.Version is { } version ? "act3autochess@" + version : match.Replay?.Version),
            ModeId = TextFact(match.Mode?.Id), Phase = live ? TextFact(replay?.Phase) : null,
            Difficulty = TextFact(Difficulty(match.Mode?.Id), "inferred"), Round = NumberFact(round, covered.HasValue ? "inferred" : "read"),
            MapId = TextFact(field?.MapId ?? match.Replay?.MapId ?? (live ? null : _boardMap)), BossId = TextFact(match.BossId),
            StrategyId = TextFact(match.StrategyId, match.StrategySource == "manual" ? "confirmed" : "read"),
            Enemies = ListFact(match.RoundEnemies is { } enemies && enemies.Round == round ? enemies.Enemies.Select(e =>
            { var source = e.Source == "manual" ? "confirmed" : "read"; return new MatchEntity
                { Id = TextFact(e.Id, source), Name = TextFact(e.Name, source) }; }).ToArray() : null),
            BannedOperators = ListFact((match.Source == "none" || ProjectingFrames) && match.BannedOperators.Length == 0 && !(live && match.BansScanned) ? null :
                match.BannedOperators.Select(n => Entity(n, _manualBans.ContainsKey(n) ? "confirmed" :
                    live || _avatarBans.Contains(n) ? "read" : "inferred")).ToArray(), live ? "read" : "inferred"),
            CustomPicks = MatchFact<Dictionary<int, MatchEntity[]>?>.Of(match.CustomPicks?.ToDictionary(
                p => p.Key, p => p.Value.Select(n => Entity(n)).ToArray())),
            Covenants = ListFact(covenants.Length == 0 ? null : covenants),
            Hp = NumberFact(live ? replay?.Hp : !covered.HasValue && hp?.Round == round ? hp?.Hp : null),
            Money = NumberFact(covered.HasValue ? covered.Value.Money : rest is null ? economy?.Money : rest.Economy.Money),
            Level = NumberFact(rest is null ? economy?.Level : rest.Economy.Level),
            Frozen = live ? BoolFact(frozen, "inferred") : BoolFact(rest?.Economy.Frozen), RefreshCost = NumberFact(rest?.Economy.RefreshCost),
            UpgradeProgress = NumberFact(rest?.Economy.UpgradeProgress),
            UpgradeCost = NumberFact(rest is null ? economy?.UpgradeCost : rest.Economy.UpgradeCost),
            BenchItems = ListFact(covered.HasValue ? null : field?.BenchItems?.Select(i => new MatchBenchItem(NumberFact(i.Col), TextFact(i.Name))).ToArray()),
            Units = ListFact(field?.Units.Select(Unit).ToArray(), inferred ? "inferred" : "read"), Shop = cards };
    }
}
