using ASPAssistant.Core.Models;
using ASPAssistant.Core.Services;
using System.Text.Json;

namespace StrongholdAssistant.Host;

public sealed record AdaptCard(int Index, string? Id, string? Name, string? Desc, double? ClearRate, double? ReachedRound, int? Rank);
public sealed record AdaptAdvice(string Status, string? Reason, int Round, string? Family, string Basis,
    AdaptCard[] Cards, string[] Assumptions);

public sealed partial class HostApi
{
    private AdaptReading? _pendingAdapt;
    internal async Task<bool> ObserveAdaptFrameAsync(byte[] frame, int width, int height)
    {
        int generation = _matchReadingGeneration;
        int? previous = _observedRound ?? Match.Economy?.Round;
        var page = await _adaptReader.ReadAsync(frame, width, height,
            Match.Solo || Match.Mode?.Id.StartsWith("mode_single_") == true);
        if (page == null) return false;
        var turnPage = page;
        if (Match.Mode == null && page.Cards.Length == 6 && page.Cards.Skip(3).All(c => c == null))
            turnPage = await _adaptReader.ReadAsync(frame, width, height, true) ?? page;
        var money = await _collectionHud!.ReadCoveredMoney(frame, Theme(Settings.GameTheme));
        lock (_historyGate)
        {
            if (generation != _matchReadingGeneration || previous != (_observedRound ?? Match.Economy?.Round)) return true;
            // 收起决策面板时 HUD 已显示本回合，重新打开仍是同一次机变。
            var round = Match.Mode?.Id is { } mode && previous is int current && HasScheduledAdapt(mode, current)
                ? current : previous + 1;
            CoverMatchHud(round, money);
            SetPhase("adapt", round, new { adapt = turnPage.Cards.Take(3).Select((c, index) =>
                new { index, id = c?.Id, name = c?.Name, desc = c?.Desc }).ToArray() });
            // 若直接在机变页启动，等休整 HUD 确认回合后再发布。
            if (round == null) _pendingAdapt = page;
            else PublishAdaptAdvice(BuildAdaptAdvice(GetMatchState(), page, round.Value));
        }
        return true;
    }

    private AdaptReader _adaptReader = null!;
    private Lazy<AdaptChoice[]> _liveTactics = null!;

    // 未识别的候选保留空位，不能用下一张卡替代。多人列表表示候选池，不判断队友已选项。
    private AdaptReading? LiveDecision(DecisionPool? pool, GameModeInfo? mode)
    {
        if (pool?.Ids == null || mode == null || pool.Ids.Length != (mode.Id.StartsWith("mode_single_") ? 3 : 6)) return null;
        var choices = pool.Family switch
        {
            "tactic" => _liveTactics.Value,
            "bounty" => AdaptReader.Bounties(Catalog),
            "shop" or "supply" => AdaptReader.Equipment(Catalog),
            _ => null
        };
        if (choices == null) return null;
        var cards = pool.Ids.Select(id => choices.FirstOrDefault(c => c.Id == id)).ToArray();
        return cards.All(c => c == null) ? null : new(pool.Family, cards);
    }
    private sealed record AdaptModel(string Version, bool Accepted, StrategyHead Clear, StrategyHead Round, bool AcceptedMulti = false);
    private Lazy<AdaptModel?> _adaptModel = null!;

    private static AdaptModel? LoadAdaptModel(string directory)
    {
        string file = Path.Combine(directory, "decision", "adapt.json");
        return File.Exists(file) ? JsonSerializer.Deserialize<AdaptModel>(File.ReadAllText(file), JsonOptions) : null;
    }

    internal AdaptAdvice BuildAdaptAdvice(MatchState s, AdaptReading page, int round)
    {
        string? mode = s.ModeId.Value;
        bool multi = mode?.StartsWith("mode_multi_", StringComparison.Ordinal) == true;
        string? basis = StrategyBasis(mode);
        var assumptions = new List<string> { "预计值按第三方复刻自带 bot 选牌后继续打完估计。",
            "悬赏卡组、部分权重、单人机密商店的槽位与非第11回合商店和战术卡池按推断模拟。" };
        if (multi) assumptions.Add("按四人房里三名电脑队友估计。轮到你时，请从还可选的牌里看排名。");
        var cards = page.Cards.Select((c,i) => new AdaptCard(i,c?.Id,c?.Name,c?.Desc,null,null,null)).ToArray();
        var model = _adaptModel.Value;
        string? reason = model is null || !SupportsModelVersion(s.GameDataVersion.Value, model.Version) ? "游戏数据版本和推荐模型对不上" :
            basis == null ? "还没认出本局模式" : mode == "mode_single_funny" ? "极速模拟没有机变" :
            !(multi ? model.AcceptedMulti : model.Accepted) ? "推荐还在调" : cards.All(c => c.Id == null) ? "这类机变还认不出" : null;
        if (reason != null) return new("unavailable",reason,round,page.Family,basis ?? "难度未知",cards,assumptions.ToArray());

        var board = s.Units.Value?.Where(u => u.Zone.Value == "board").ToArray();
        int level = multi ? 0 : int.Parse(mode!.AsSpan(12));
        string difficulty = Difficulty(mode)!;
        int cap = difficulty == "FUNNY" ? 14 : 15;
        foreach (var (c,i) in page.Cards.Select((c,i) => (c,i)))
        {
            if (c == null) continue;
            var x = new Dictionary<string,double> { [mode!] = 1, [difficulty] = 1,
                ["difficulty"] = level/20d, ["round"] = round/15d,
                ["hp"] = (s.Hp.Value ?? 0)/40d, ["funds"] = (s.Money.Value ?? 0)/30d,
                ["center"] = (s.Level.Value ?? 0)/6d, ["count"] = (board?.Length ?? 0)/12d,
                ["tiers"] = (board?.Sum(u => u.Tier.Value ?? 0) ?? 0)/40d, [page.Family] = 1,
                [c.Id] = 1, ["cardTier"] = (c.Tier ?? 0)/6d, [difficulty + "/" + c.Id] = 1 };
            cards[i] = cards[i] with { ClearRate = 1/(1+Math.Exp(-model!.Clear.Score(x))),
                ReachedRound = Math.Clamp(cap+model.Round.Score(x),round,Math.Max(cap,round)) };
        }
        int rank = 0;
        foreach (var c in cards.Where(c => c.Id != null).OrderByDescending(c => c.ClearRate).ThenByDescending(c => c.ReachedRound))
            cards[c.Index] = c with { Rank = ++rank };
        return new("ok",null,round,page.Family,basis!,cards,assumptions.ToArray());
    }

    internal void PublishAdaptAdvice(AdaptAdvice advice)
    {
        if (Match.AdaptAdvice is { } old && old.Round == advice.Round && old.Family == advice.Family
            && old.Status == advice.Status && old.Basis == advice.Basis && old.Reason == advice.Reason
            && old.Cards.SequenceEqual(advice.Cards)) return;
        Match = Match with { AdaptAdvice = advice };
        Changed?.Invoke("match", Match);
    }
}
