using System.Text.Json;
using ASPAssistant.Core.Models;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public sealed class LiveFeatureTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private static string Data => Path.Combine(AppContext.BaseDirectory, "data");
    private Action<ReplayFrame> _send = null!;
    private int _screenshots;
    public void Dispose() => _root.Delete(true);

    private async Task<HostApi> Create()
    {
        var api = await HostApi.CreateAsync(Data, _root.FullName);
        api.EnableLive(() => _screenshots++, pending => pending, publish => { _send = publish; return null; });
        return api;
    }

    private static readonly ReplayOperatorOffer Card = new()
    {
        Kind = "char", Slot = 2, Price = 1, Locked = true, Elite = false,
        ChessId = "chess_char_1_01_b", CharId = "char_328_cammou", Tier = 1
    };
    private static readonly ReplayItemOffer Hammer = new()
    {
        Kind = "item", Slot = 3, Price = 2, Locked = true, Elite = false, ChessId = "chess_item_1_01_e_a"
    };
    private static readonly ReplayStockedShop Shop = new()
    {
        State = "open", Offers = [Card, Hammer], Money = 9, Level = 1, UpgradeCost = 4
    };
    private static readonly ReplayFrame Frame = new("ready", 1, 1, 1, "V3_1_1", DateTimeOffset.UtcNow.ToString("O"),
        Mode: new("mode_single_18", "规程等级18"), MapId: "m04", Bans: ["yan"], Board: [], Bench: new([], []),
        Shop: Shop, Phase: "prep", Hp: 30, BannedOperators: ["凯尔希"]);

    [Fact]
    public async Task PreservesSlotsAndRejectsStaleOrUnknownTargets()
    {
        var api = await Create();
        await api.SaveSessionAsync(new(null, [], ["卡达"]));
        _send(Frame);
        var state = api.GetMatchState();
        Assert.Equal("act3autochess@V3_1_1", state.GameDataVersion.Value);
        Assert.Equal(30, state.Hp.Value);
        Assert.Equal("prep", state.Phase!.Value);
        Assert.Equal(9, state.Money.Value);
        Assert.Null(state.RefreshCost.Value);
        Assert.True(state.Frozen.Value);
        Assert.Equal("inferred", state.Frozen.Source);
        Assert.Null(state.Shop[0].Bought.Value);
        Assert.Equal("卡达", state.Shop[2].Card.Value!.Name.Value);
        Assert.Equal("维式重锤", state.Shop[3].Card.Value!.Name.Value);
        Assert.Equal("read", state.BannedOperators.Source);
        var model = api.ModelShelf(state, Shop, out var slots)!;
        Assert.Equal(2, slots[5]);
        Assert.Equal(3, slots[2]);
        Assert.Equal("卡达", model.Shop[5].Card.Value!.Name.Value);
        Assert.Equal("维式重锤", model.Shop[2].Card.Value!.Name.Value);
        Assert.True(model.Shop[4].Bought.Value);
        Assert.Null(state.Shop[4].Bought.Value);
        Assert.Equal(2, Assert.Single(api.Match.LiveShopMarks!).Slot);
        Assert.Equal("卡达", Assert.Single(api.LiveTargets).Name);
        _send(Frame with { Sequence = 2, Shop = Shop with { Offers = [Card with { CharId = null, Locked = false }, Hammer] } });
        Assert.Null(api.GetMatchState().Frozen.Value);
        Assert.Null(api.GetMatchState().Shop[2].Card.Value);
        Assert.Empty(api.LiveTargets);
        _send(Frame);
        Assert.Empty(api.LiveTargets);
        _send(Frame with { Sequence = 3, Shop = Shop with { State = "choice", Offers = [Card with { Price = 0 }] } });
        Assert.Equal(0, api.GetMatchState().Shop[2].Price.Value);
        Assert.Null(api.GetMatchState().Frozen.Value);
        Assert.Single(api.LiveTargets);
        api.SaveSettings(api.Settings with { ShopMarkers = false });
        Assert.Empty(api.LiveTargets);
        api.SaveSettings(api.Settings with { ShopMarkers = true });
        Assert.Single(api.LiveTargets);
        _send(new("disconnected", 1, 4));
        Assert.Empty(api.LiveTargets);
        Assert.Null(api.Match.LiveShopMarks);
        Assert.Null(api.GetMatchState().Shop[2].Card.Value);
        Assert.Equal(0, _screenshots);
        await api.StopLiveAsync();
    }

    [Fact]
    public async Task InvalidResetRejectsLateFramesAndKeepsUnconfirmedJoinOutOfHistory()
    {
        var api = await Create();
        await api.SaveSessionAsync(new(null, [], ["卡达"]));
        _send(Frame);
        var first = Assert.Single(api.History());
        Assert.Single(api.LiveTargets);
        _send(new("invalid", 2, 2));
        _send(Frame with { Sequence = 99 });
        Assert.Null(api.Match.ReplayTable);
        Assert.Empty(api.LiveTargets);
        Assert.Null(api.Placement);
        _send(new("ready", 2, 3, 4, "V3_1_1", Frame.At));
        Assert.Null(api.Match.Mode);
        Assert.Null(api.Match.ReplayTable!.Shop);
        Assert.Null(api.Match.ReplayTable.Board);
        Assert.Null(api.Match.AdaptAdvice);
        Assert.Empty(api.Match.BannedOperators);
        Assert.Equal(first.Id, Assert.Single(api.History()).Id);
        _send(Frame with { MatchId = 3, Sequence = 4 });
        Assert.Equal(2, api.History().Length);
        Assert.Equal(first, api.History().Single(r => r.Id == first.Id));
        Assert.Equal(0, _screenshots);
        await api.StopLiveAsync();
    }

    [Fact]
    public async Task HistoryKeepsOnlyConfirmedRoundStartsAndRespectsDeletion()
    {
        var api = await Create();
        _send(Frame);
        Assert.Empty(Assert.Single(api.History()).Local!.Rounds);
        api.SetOperatorBanned("凯尔希", false);
        _send(Frame with { Sequence = 2, Funds = new(9, 1, 4, 12) });
        Assert.Empty(api.Match.BannedOperators);
        _send(Frame with { Sequence = 3, Funds = new(9, 1, 4, 12) });
        var first = Assert.Single(api.History());
        Assert.Single(first.Local!.Rounds);
        Assert.Empty(first.Local.BannedOperators);
        api.DeleteRecord(first.Id);
        _send(Frame with { Sequence = 4, Round = 2 });
        Assert.Empty(api.History());
        _send(Frame with { MatchId = 2 });
        Assert.Equal("凯尔希", Assert.Single(api.Match.BannedOperators));
        Assert.NotEqual(first.Id, Assert.Single(api.History()).Id);
        await api.StopLiveAsync();
    }

    [Fact]
    public async Task LiveQueriesAreReadOnlyAndWaitingDoesNotCrossSources()
    {
        var api = await Create();
        _send(Frame);
        Task<object?> Read(string path) => api.RouteLocalAsync("GET", new("http://localhost/v1/" + path), [],
            CancellationToken.None, (_, _, _) => throw new InvalidOperationException());
        Assert.IsType<FieldState>(await Read("field"));
        var turn = JsonSerializer.SerializeToElement(await Read("turn"), HostApi.JsonOptions);
        Assert.Equal("rest", turn.GetProperty("phase").GetString());
        Assert.Equal(403, (await Assert.ThrowsAsync<LocalApiError>(() => Read("screenshot"))).Status);
        var pending = Read("turn?wait=4&after=" + turn.GetProperty("turnId").GetString());
        await api.InvokeAsync("selectMatchSource", [JsonSerializer.SerializeToElement("screenshot")]);
        Assert.Equal(409, (await Assert.ThrowsAsync<LocalApiError>(() => pending)).Status);
        Assert.Null(api.Field);
        Assert.Equal(1, _screenshots);
        await api.StopLiveAsync();
    }

    [Fact]
    public async Task AdviceFollowsTheCurrentShelfAndLeavesWithIt()
    {
        var api = await Create();
        var lineup = await api.SaveLineupAsync(new("", "测试", [new("卡达")], "user", null, default)
            { Goals = [new("lethania", 1)] });
        await api.SaveSessionAsync(new(lineup.Id, [], ["卡达"]));
        api.SaveSettings(api.Settings with { ShopAdvice = true });
        var response = new TaskCompletionSource<ShopAdvice>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleared = false;
        api.Changed += (kind, value) =>
        {
            if (kind != "shopAdvice" || value is not ShopAdvice advice) return;
            if (advice.LiveMatchId != null) response.TrySetResult(advice);
            else cleared = advice.Action == null;
        };
        try
        {
            _send(Frame);
            var answer = await response.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(Frame.MatchId, answer.LiveMatchId);
            Assert.Equal(Frame.Sequence, answer.LiveSequence);
            Assert.DoesNotContain("targetCovenant", answer.MissingInputs);
            Assert.DoesNotContain("model", answer.MissingInputs);
            if (answer.Action is { Kind: "buy" } buy)
                Assert.Equal((Card.Slot, Card.CharId), (buy.ShopSlot, buy.TargetId));
            _send(Frame with { Sequence = 2, Phase = "battle", Shop = new ReplayClosedShop { State = "closed" } });
            Assert.True(cleared);
            Assert.Empty(api.LiveTargets);
        }
        finally { api.CloseShopAdvice(); await api.StopLiveAsync(); }
    }

    private sealed record Example(MatchState State, ShopContext Context);

    [Fact]
    public void OnlyStableModelActionsAreRemappedToServiceSlots()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "shop-policy.json");
        var cases = JsonSerializer.Deserialize<Example[]>(File.ReadAllText(path), HostApi.JsonOptions)!;
        using var policy = new ShopPolicy(Path.Combine(Data, "models", "garrison-sp3"));
        var slots = Enumerable.Range(0, 6).ToDictionary(i => i, i => 5 - i);
        int buys = 0;
        foreach (var example in cases)
        {
            var state = example.State with { RefreshCost = MatchFact<int?>.Unknown };
            var live = policy.PredictLive(1, state, example.Context, slots);
            Assert.Null(live.Preference);
            if (live.Action == null) continue;
            Assert.NotEqual("refresh", live.Action.Kind);
            if (live.Action.ShopSlot != null) buys++;
            foreach (int cost in new[] { 0, 1, state.Money.Value!.Value + 1 })
            {
                var result = policy.Predict(1, state with { RefreshCost = MatchFact<int?>.Of(cost) }, example.Context);
                var action = result.Action;
                Assert.Equal(live.Action, action?.ShopSlot is int pos ? action with { ShopSlot = slots[pos] } : action);
            }
        }
        Assert.True(buys > 0);
    }
}
