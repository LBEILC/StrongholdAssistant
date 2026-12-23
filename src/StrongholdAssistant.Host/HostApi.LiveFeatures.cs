using System.Text.Json;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Services;

namespace StrongholdAssistant.Host;

internal sealed record LiveShopMark(int Slot, bool Tracked, bool Secondary, bool Key);

public sealed partial class HostApi
{
    internal ShopItem[] LiveTargets { get; private set; } = [];
    private string? _liveRecord;
    private int? _liveEquipmentSlot;
    private int? _liveShopRound;

    private string? LiveCardName(ReplayOffer offer) => offer is ReplayOperatorOffer op
        ? LiveOperatorName(op.CharId, op.ChessId) : LiveEquipmentName(offer.ChessId);

    private string[] LiveBans(ReplayFrame? frame)
    {
        var banned = (frame?.BannedOperators ?? []).ToHashSet();
        foreach (var (name, value) in _manualBans)
            if (value) banned.Add(name); else banned.Remove(name);
        return banned.Order(StringComparer.Ordinal).ToArray();
    }

    // 必须在本席快照赋值后、追踪和推荐重算前调用。切源的空帧也要撤销上一局的状态。
    private void ApplyLiveFeatures(ReplayFrame? frame, bool newMatch)
    {
        if (_sources is not { Live: true }) return;
        if (newMatch || frame == null)
        {
            LiveTargets = [];
            _liveRecord = null;
            _liveShopRound = _liveEquipmentSlot = null;
            lock (_fieldGate)
            {
                ResetShopHistory();
                _decision = null;
                _turnId = null;
                _settlement = null;
                _lastRound = null;
                _turnChanged.TrySetResult();
                _turnChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
        if (frame != null)
            Match = Match with { BannedOperators = LiveBans(frame), BansScanned = frame.BannedOperators != null };
        ApplyLiveField(frame, newMatch);
        if (frame == null)
        {
            SetPhase("unknown");
            return;
        }

        bool regular = frame.Shop is ReplayStockedShop { State: "open" };
        if (_liveShopRound != frame.Round || !regular)
        {
            _liveEquipmentSlot = null;
            _liveShopRound = frame.Round;
        }
        if (frame is { Round: int round, Hp: int hp })
        {
            if (_adviceHp is { } previous && previous.Round + 1 == round)
                _lastRound = new(previous.Round, hp - previous.Hp, null, null);
            RecordAdviceHp(round, hp);
        }
        if (frame.Decision is { } page && frame.Round is int decisionRound)
        {
            SetPhase("adapt", decisionRound, new { adapt = page.Cards.Select((c, index) =>
                new { index, id = c?.Id, name = c?.Name, desc = c?.Desc }).ToArray() });
            Match = Match with { AdaptAdvice = BuildAdaptAdvice(GetMatchState(), page, decisionRound) };
        }
        else SetPhase(frame.Shop is ReplayStockedShop ? "rest"
            : frame.Phase == "battle" ? "battle" : "unknown", frame.Round);
        RecordLiveHistory(frame);
    }

    // 只写既有历史结构。中途加入不能把当前余额当作回合起始资金。
    private void RecordLiveHistory(ReplayFrame frame)
    {
        if (frame.Round is not int round || frame.At == null || Match.Mode == null || LiveCheck) return;
        lock (_historyGate)
        {
            string now = DateTimeOffset.UtcNow.ToString("O");
            if (_liveRecord == null)
            {
                _liveRecord = Guid.NewGuid().ToString("N");
                var lineup = _trackingTarget == null ? null : JsonSerializer.Deserialize<LineupDto>(
                    JsonSerializer.Serialize(_trackingTarget, JsonOptions), JsonOptions);
                _history.Add(new(_liveRecord, now, new(Match.Mode, Match.Solo, Match.StrategyId, Match.Covenants,
                    Match.BannedOperators, Match.BossId, lineup, [], null, now), null));
            }
            int i = _history.FindIndex(r => r.Id == _liveRecord);
            if (i < 0) return; // 用户删除的记录不重新创建。
            var record = _history[i];
            var local = record.Local!;
            var rounds = local.Rounds;
            if (Match.Economy is { StartMoney: int money } economy && economy.Round == round && !rounds.Any(r => r.Round == round))
                rounds = [.. rounds, new(round, money)];
            if (local.LastRound == round && local.Rounds == rounds && local.StrategyId == Match.StrategyId
                && local.BossId == Match.BossId && local.Covenants.SequenceEqual(Match.Covenants)
                && local.BannedOperators.SequenceEqual(Match.BannedOperators)) return;
            _history[i] = record with { Local = local with { Rounds = rounds, LastRound = round, LastSeenAt = now,
                StrategyId = Match.StrategyId, BossId = Match.BossId, Covenants = Match.Covenants, BannedOperators = Match.BannedOperators } };
            SaveHistory();
        }
    }

    private void RefreshLiveShop(bool publishingMatch)
    {
        LiveTargets = [];
        if (Match.Replay?.Shop is not ReplayStockedShop shop) return;
        var cards = shop.Offers.Select(o => new ShopItem { SlotIndex = o.Slot, Name = LiveCardName(o) ?? "", Price = o.Price }).ToArray();
        UpdateShopTracking(cards);
        if (Settings.ShopMarkers)
            LiveTargets = cards.Where(c => c.IsTracked || c.IsSecondary).ToArray();
        var marks = LiveTargets.Select(c => new LiveShopMark(c.SlotIndex, c.IsTracked, c.IsSecondary, c.IsKey)).ToArray();
        if ((Match.LiveShopMarks ?? []).SequenceEqual(marks)) return;
        Match = Match with { LiveShopMarks = marks };
        if (!publishingMatch) Changed?.Invoke("match", Match);
    }

    // 策略模型按“装备在左、干员靠右”编码，业务货架按干员序号加末尾装备编码。
    // 只在布局可证时转换，空位不向前压缩。此映射不用作屏幕坐标。
    internal MatchState? ModelShelf(MatchState state, ReplayStockedShop shelf, out Dictionary<int, int> serviceSlots)
    {
        serviceSlots = [];
        var equipment = shelf.Offers.OfType<ReplayItemOffer>().ToArray();
        if (equipment.Length > 1) return null;
        if (equipment.Length == 1) _liveEquipmentSlot = equipment[0].Slot;
        if (_liveEquipmentSlot is not (>= 1 and <= 5)) return null;
        int count = _liveEquipmentSlot.Value;
        var slots = new MatchState().Shop;
        for (int i = 0; i < slots.Length; i++) slots[i] = new() { Bought = BoolFact(true, "inferred") };
        foreach (var card in shelf.Offers)
        {
            bool item = card is ReplayItemOffer;
            if (!item && card.Slot >= count) return null;
            int model = item ? 5 - count : 6 - count + card.Slot;
            serviceSlots[model] = card.Slot;
            slots[model] = state.Shop[card.Slot];
        }
        return state with { Shop = slots };
    }
}
