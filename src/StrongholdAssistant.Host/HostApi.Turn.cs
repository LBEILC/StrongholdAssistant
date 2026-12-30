using System.Diagnostics;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Placement;
using ASPAssistant.Core.Services;

namespace StrongholdAssistant.Host;

public sealed partial class HostApi
{
    private string _phase = "unknown";
    private string? _turnId;
    private (int? Round, string Phase)? _decision;
    private long _decisionSerial;
    private object? _options;
    private CollectedResult? _settlement;

    private static bool HasScheduledAdapt(string mode, int round) => mode switch
    {
        "mode_single_funny" => false,
        "mode_multi_funny" => round is 3 or 9,
        "mode_multi_normal" => round is 6 or 9,
        _ when mode.StartsWith("mode_single_") && int.TryParse(mode.AsSpan(12), out int n) && n <= 8 => round is 6 or 9,
        _ => round is 3 or 9 or 11
    };

    private object GetSchedule()
    {
        var match = Match;
        if (match.Mode?.Id is not { } mode) return Array.Empty<object>();
        return _boardRouteStore.Schedule(mode).Select(r => new { round = r.Round, boss = r.Bosses.Length > 0,
            adapt = HasScheduledAdapt(mode, r.Round), enemies = _placementAdapter.PossibleEnemies(r.SpawnRound, mode, match.EnemyTypes,
                r.Bosses, match.BossId) }).ToArray();
    }

    private sealed record LastRound(int Round, int? HpChange, int? Leaks, bool? Cleared);
    private LastRound? _lastRound;
    private RestReading? _previousShop;
    private readonly ShopStateStabilizer _turnShop = new();
    private int? _battleRound;
    private TaskCompletionSource _turnChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // 仅保留最近主画面的格子读数；未看到的格子不能作为空位。
    private sealed record RestCells(DateTimeOffset At, int? Round, string? MapId, IReadOnlyDictionary<FieldCell, int> Cells);
    private RestCells? _restCells;

    private static int? BenchFree(IReadOnlyDictionary<FieldCell, int>? cells, HashSet<FieldCell> occupied)
    {
        if (occupied.Count(c => c.Zone == "bench") == 10) return 0;
        if (cells == null) return null;
        int free = 0;
        for (int i = 1; i <= 10; i++)
        {
            var cell = new FieldCell("bench", i, 0);
            if (occupied.Contains(cell)) continue;
            if (!cells.TryGetValue(cell, out int tier) || tier < 0) return null;
            if (tier == 0) free++;
        }
        return free;
    }

    private object RestOptions(MatchState state, bool batchOnly = false)
    {
        var units = state.Units.Value;
        var mapId = state.MapId.Value;
        var round = state.Round.Value;
        var field = Field?.Round == round ? Field : null;
        var occupied = field?.Units.Select(u => u.Cell).ToHashSet() ?? [];
        foreach (var s in field?.Summons ?? []) occupied.Add(new(s.Zone, s.Col, s.Row));
        var cells = !LiveMatchSource && round.HasValue && _restCells?.Round == round && _restCells.At >= _actionsAppliedAt
            && field?.Round == round ? _restCells.Cells : null;
        var shop = state.Shop.Select((c, i) => new { slot = i + 1, name = c.Card.Value?.Name.Value, sold = c.Bought.Value,
            shortfall = c.Bought.Value == false && c.Price.Value is int price && state.Money.Value is int money
                ? Math.Max(0, price - money) : (int?)null }).ToArray();
        if (batchOnly) return new { money = state.Money.Value, benchFree = BenchFree(cells, occupied), shop };
        bool Empty(FieldCell c) => cells != null && cells.TryGetValue(c, out int tier) && tier == 0 && !occupied.Contains(c);
        string Code(FieldCell c) => c.Zone == "bench" ? $"bench:{c.Col}" : PlacementCells.Code(new(c.Col, c.Row));
        var map = cells != null && mapId != null && _restCells!.MapId == mapId && state.ModeId.Value != null
            && !_boardRouteStore.IsBossRound(round!.Value, Match.Solo, state.ModeId.Value) ? _placementAdapter.FindMap(mapId) : null;
        var terrain = map?.AllCells().Where(t => t.Cell.Col is >= 0 and <= 6 && t.Cell.Row < 4 && GarrisonMap.CanDeploy(t.Type, false))
            .Select(t => (Cell: new FieldCell("board", t.Cell.Col, t.Cell.Row), High: t.Type == BoardCellType.High)).ToArray();
        string[]? Free(bool high)
        {
            if (terrain == null) return null;
            var group = terrain.Where(t => t.High == high).Select(t => t.Cell).ToArray();
            var empty = group.Where(Empty).Select(Code).ToArray();
            return empty.Length > 0 || group.All(c => cells!.ContainsKey(c) || occupied.Contains(c)) ? empty : null;
        }
        var benchCells = Enumerable.Range(1, 10).Select(i => new FieldCell("bench", i, 0)).ToArray();
        bool? benchFull = benchCells.All(occupied.Contains) ? true : cells == null ? null : benchCells.Any(Empty) ? false :
            benchCells.All(c => occupied.Contains(c) || cells.GetValueOrDefault(c) > 0) ? true : null;
        var positions = units?.Select(u => (Zone: u.Zone.Value, Unit: new {
            cell = Code(new(u.Zone.Value!, u.Col.Value!.Value, u.Row.Value!.Value)), name = u.Operator.Value?.Name.Value })).ToArray();
        var board = positions?.Where(p => p.Zone == "board").Select(p => p.Unit).ToArray();
        var bench = positions?.Where(p => p.Zone == "bench").Select(p => p.Unit).ToArray();
        // 视野不全仍列出已知干员，但不能从名单长度推断真实人数和上限。
        int? deployed = terrain != null && terrain.All(t => occupied.Contains(t.Cell) || cells!.ContainsKey(t.Cell))
            ? board?.Length : null;
        if (LiveMatchSource && Match.Replay is { } live)
        {
            deployed = live.Board?.Length;
            benchFull = live.Bench == null ? null : live.Bench.Units.Length >= 10;
        }
        return new { mapId, terrainSource = map == null ? "unknown" : "inferred",
            money = state.Money.Value, refreshCost = state.RefreshCost.Value, upgradeCost = state.UpgradeCost.Value,
            board, bench, deployed, deployLimit = LiveMatchSource ? null : deployed + _matchRest?.Economy.RemainingDeploy,
            ground = Free(false), high = Free(true), benchFull, shop };
    }

    private void SetPhase(string phase, int? round = null, object? options = null, CollectedResult? result = null, bool shopTransition = false)
    {
        lock (_fieldGate)
        {
            if (phase != "rest") { _previousShop = null; _restCells = null; }
            if (phase != "unknown" && phase != "rest") _turnShop.Reset();
            if (phase == "battle") _battleRound = round;
            if (_turnId != null && phase is "adapt" or "over" && (_battleRound ?? _matchHp?.Round) is int completed)
            {
                _lastRound = new(completed, null, result?.RoundLeaks ?? (_lastRound?.Round == completed ? _lastRound.Leaks : null),
                    result?.Cleared ?? (_lastRound?.Round == completed ? _lastRound.Cleared : null));
                if (result?.RoundLeaks is int leaks)
                    _shopHistory[completed] = (_shopHistory.GetValueOrDefault(completed).Loss, leaks);
            }
            if (phase == "rest") _battleRound = null;
            var priorResult = _decision?.Phase == "over" ? _settlement : null;
            bool decision = phase is not ("unknown" or "battle");
            if (decision && (_decision != (round, phase) || _phase != phase))
            {
                if (_decision != (round, phase))
                    _turnId = (round.HasValue ? $"r{round}-" : "") + $"{phase}-{++_decisionSerial}";
                _decision = (round, phase);
                _turnChanged.TrySetResult();
                _turnChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            if (phase == "battle") _decision = null;
            _settlement = result is null ? (phase == "unknown" ? priorResult : null) : result with
            {
                Cleared = result.Cleared ?? priorResult?.Cleared, FinalHp = result.FinalHp ?? priorResult?.FinalHp,
                ReachedRound = result.ReachedRound ?? priorResult?.ReachedRound
            };
            _phase = phase;
            if (phase != "rest") LeaveAdviceShop(!shopTransition);
            _options = options;
        }
    }

    private async Task<object> ReadTurnAsync(Uri uri, CancellationToken token)
    {
        var session = ScreenshotSession;
        var live = LiveMatchSource ? Match.Replay?.MatchId : null;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        if (!int.TryParse(query["wait"] ?? "0", out int seconds) || seconds < 0)
            throw new LocalApiError(400, "等待秒数无效");
        var deadline = TimeSpan.FromSeconds(Math.Min(seconds, 600));
        var clock = Stopwatch.StartNew();
        bool waitedForField = false;
        while (true)
        {
            Task changed;
            TimeSpan left;
            lock (_fieldGate)
            {
                left = deadline - clock.Elapsed;
                bool decision = _phase is not ("unknown" or "battle");
                if (left <= TimeSpan.Zero || decision && _turnId != query["after"])
                {
                    var state = GetMatchState();
                    if (live != null || _phase != "rest" || state.Units.Value != null || waitedForField)
                        return new { turnId = decision ? _turnId : null, phase = _phase, state,
                            fieldReason = _phase == "rest" && state.Units.Value == null ? live != null ? "等待本席棋盘数据" : FieldTimeout : null,
                            lastRound = _lastRound, options = _phase == "rest" ? RestOptions(state) : _options,
                            result = _phase != "over" || _settlement is null ? null : new { _settlement.Cleared, _settlement.ReachedRound, hp = _settlement.FinalHp } };
                    waitedForField = true;
                    var budget = seconds == 0 || left > FirstFieldWait ? FirstFieldWait : TimeSpan.FromTicks(Math.Max(0, left.Ticks));
                    changed = WaitForFieldAsync(state.Round.Value, budget, token);
                }
                else changed = _turnChanged.Task.WaitAsync(left, token);
            }
            try { await changed; }
            catch (TimeoutException) { }
            if (session != ScreenshotSession || live != null && live != Match.Replay?.MatchId)
                throw new LocalApiError(409, "对局或来源已切换。");
        }
    }

    internal async Task ObserveBoardTurn(byte[] frame, DateTimeOffset at, EconomyReading? economy, bool main, bool visible, IReadOnlyList<ShopItem> shop)
    {
        var cards = visible ? shop.Where(c => c.SlotIndex is >= 0 and <= 5 && c.Name.Length > 0)
            .OrderBy(c => c.SlotIndex).Select(c => (c.SlotIndex, c.Name, c.Price)).ToArray() : [];
        var rest = main && economy is { IsRest: true }
            ? new RestReading(economy, cards, visible ? _shopReader?.EmptySlots ?? [] : []) : null;
        bool stable;
        lock (_fieldGate)
        {
            // 截图可能早于刚结束的动作，不能用迟到的旧帧恢复已购卡或原格。
            if (at < _actionsAppliedAt) return;
            if (_priorAdviceMode != null && _priorAdviceMode != Match.Mode?.Id
                || rest?.Economy.Round < _countedRound || rest?.Economy.Round < _adviceHp?.Round)
                ResetShopHistory();
            _coveredHud = null;
            _matchRest = rest;
            if (rest?.Economy.Round is not int round)
            {
                LeaveAdviceShop();
                if (economy is { IsRest: false, Round: not null }) SetPhase("battle", economy.Round);
                else if (economy is { IsRest: true }) SetPhase("unknown");
                return;
            }
            _turnShop.TryUpdate(shop, out var stabilized, visible);
            var previous = _previousShop;
            stable = visible && stabilized.Count == cards.Length && rest.Economy.Money != null
                && previous?.Economy.Round == round && previous.Economy.Money == rest.Economy.Money
                && previous.Cards.SequenceEqual(cards) && previous.Empty.SequenceEqual(rest.Empty)
                && (cards.Length > 0 || rest.Empty.Length == 6);
            bool completeFrame = visible && rest.Cards.Length + rest.Empty.Length == 6 && rest.Economy.Money.HasValue
                && rest.Economy.Level.HasValue && rest.Economy.Frozen.HasValue && rest.Economy.RefreshCost.HasValue;
            if (completeFrame && AdviceMode && _phase == "battle" && _battleRound == round - 1)
                _openingShopFrame = rest;
            if (_openingShopFrame != null && !SameShopFrame(_openingShopFrame, rest)) _openingShopFrame = null;
            if (!stable) SetPhase("unknown", shopTransition: completeFrame);
            else if (!completeFrame) LeaveAdviceShop();
            if (completeFrame && _pendingShopFrame != null && !SameShopFrame(_pendingShopFrame, rest))
                _roundActionsComplete = false;
            _shopEconomyStable = completeFrame && stable && _priorAdviceMode == Match.Mode?.Id && previous != null
                && ReferenceEquals(_priorAdviceRest, previous) && SameShopFrame(previous, rest);
            if (!_shopEconomyStable) ClearShopAdvice();
            if (completeFrame && !_shopEconomyStable) _pendingShopFrame = rest;
            _priorAdviceRest = rest;
            _priorAdviceMode = Match.Mode?.Id;
            _previousShop = rest;
            if (_matchHp?.Round == round && _matchHp.Value.Hp != null)
            {
                if (stable) SetPhase("rest", round);
                return;
            }
        }

        int current = rest.Economy.Round.Value;
        var hp = _collectionHud is null ? null :
            (await _collectionHud.ReadVitals(frame, rest.Economy, Theme(Settings.GameTheme))).Hp;
        lock (_fieldGate)
        {
            if (!ReferenceEquals(rest, _matchRest)) return;
            if (_matchHp?.Round != current)
                _lastRound = _turnId != null && _matchHp is { } old ? new(current - 1, current == old.Round + 1 ? hp - old.Hp : null, null, null) : null;
            if (hp.HasValue)
            {
                _matchHp = (current, hp);
                RecordAdviceHp(current, hp.Value);
            }
            if (stable) SetPhase("rest", current);
        }
    }

    internal async Task ObserveOtherTurn(byte[] frame, int width, int height)
    {
        var generation = _matchReadingGeneration;
        var picks = await _customPickReader.ReadAsync(frame, width, height);
        await ObserveOtherTurn(frame, width, height, picks, generation);
    }

    private async Task ObserveOtherTurn(byte[] frame, int width, int height, CustomPickReading? picks, int generation)
    {
        var result = await _collectionHud!.ReadResult(frame);
        if (generation != _matchReadingGeneration) return;
        if (result is not null) { SetPhase("over", result: result); return; }
        if (picks is { IsFinal: false })
        {
            SetPhase("custom", options: new { custom = picks.Cards.Where(c => c.State != CustomPickCardState.Banned)
                .GroupBy(c => c.Tier).Select(g => new { tier = g.Key, operators = g.Select(c => c.Name).ToArray() }).ToArray() });
            return;
        }
        // 开局快路径也要记录已选定的策略；等待跳页期间不再发布可操作的选择点。
        if (await _strategyReader.ReadSelectionAsync(frame, width, height) is { } selected)
        {
            if (generation != _matchReadingGeneration) return;
            if (Match.StrategySource == null)
            {
                ApplyRecognizedStrategy(selected);
                CollectOpening(frame, "info");
            }
            SetPhase("unknown");
            return;
        }
        var strategies = await _strategyReader.ReadOptionsAsync(frame, width, height);
        if (generation != _matchReadingGeneration) return;
        if (strategies != null) SetPhase("strategy", options: new { strategies });
        else SetPhase("unknown");
    }
}
