using System.Text.Json;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public sealed class LiveMatchProjectionTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private Task<HostApi> Create() => HostApi.CreateAsync(Path.Combine(AppContext.BaseDirectory, "data"), _root.FullName);
    public void Dispose() => _root.Delete(true);

    private const string Snapshot = """
        {"matchId":1,"mode":"passive","status":"ready","sequence":1,"round":1,"gameVersion":"V3_1_1","eventTime":1000,
         "fields":{
           "opening":{"source":"passive","valid":true,"confirmation":"server","value":{"modeId":"mode_single_18","mapId":"act3autochess_m04"}},
           "bans":{"source":"passive","valid":true,"confirmation":"server","value":["yan"]},
           "enemies":{"source":"passive","valid":true,"confirmation":"server","value":{"scope":"local","items":[{"id":"enemy_1007_slime","name":"源石虫","count":2}]}},
           "layers":{"source":"passive","valid":true,"confirmation":"server","value":[{"id":"siracusa","layers":0}]},
           "live":{"source":"passive","valid":true,"confirmation":"server","value":{
             "strategyId":"band_cannot","bossId":"enemy_1521_dslily","hiddenBossId":"enemy_9035_acspider",
             "enemyTypes":["INVISIBLE","DOT"],"bannedOperators":["幽灵鲨"],"hp":25,"phase":"prep",
             "funds":{"money":5,"level":1,"upgradeCost":5,"startMoney":6},
             "levels":[{"id":"solo","level":1},{"id":"siracusa","level":2}]}}}}
        """;

    [Fact]
    public async Task LiveDecisionUsesCatalogOrderWithoutFillingUnknownCardsOrKeepingTheLastAdvice()
    {
        var api = await Create();
        Action<ReplayFrame> send = null!;
        api.EnableLive(() => throw new InvalidOperationException(), task => task, callback => { send = callback; return null; });
        var json = Snapshot.Replace("\"round\":1", "\"round\":3").Replace("\"hp\":25",
            """ "decision":{"family":"bounty","ids":["enemyeffect_15_5","unknown","enemyeffect_11_6"]},"hp":25 """);
        var frame = api.ReadLiveSnapshot(json);
        send(frame);
        var advice = Assert.IsType<AdaptAdvice>(api.Match.AdaptAdvice);
        Assert.Equal("ok", advice.Status);
        Assert.Equal("enemyeffect_15_5", advice.Cards[0].Id);
        Assert.Null(advice.Cards[1].Rank);
        Assert.Equal("enemyeffect_11_6", advice.Cards[2].Id);
        Assert.Single(advice.Cards, c => c.Rank == 1);
        Assert.Null(api.ReadLiveSnapshot(json.Replace("prep", "battle")).Decision);
        Assert.Null(api.ReadLiveSnapshot(json.Replace("bounty", "other")).Decision);
        Assert.Null(api.ReadLiveSnapshot(json.Replace("mode_single_18", "mode_multi_normal")).Decision);
        send(frame with { Sequence = 2, Decision = null });
        Assert.Null(api.Match.AdaptAdvice);
        await api.StopLiveAsync();
    }

    [Fact]
    public async Task LiveOpeningPredictsWithManualIncomeAndPreservesEditsUntilMatchChanges()
    {
        var api = await Create();
        Action<ReplayFrame> send = null!;
        var advice = new TaskCompletionSource<StrategyAdvice>(TaskCreationOptions.RunContinuationsAsynchronously);
        api.Changed += (name, data) =>
        {
            if (name == "match" && data is MatchInfo { StrategyAdvice: { } value }) advice.TrySetResult(value);
        };
        int screenshots = 0;
        api.EnableLive(() => screenshots++, pending => pending, callback => { send = callback; return null; });
        var frame = api.ReadLiveSnapshot(Snapshot);
        Assert.Equal(("ready", "prep", 25), (frame.Status, frame.Phase, frame.Hp));
        Assert.Equal("幽灵鲨", Assert.Single(frame.BannedOperators!));
        send(frame);
        Assert.Equal("enemy_1521_dslily", api.Match.BossId);
        Assert.Equal(new[] { "INVISIBLE", "DOT" }, api.Match.EnemyTypes);
        Assert.Equal(("band_cannot", "recognized"), (api.Match.StrategyId, api.Match.StrategySource));
        Assert.Equal("源石虫", Assert.Single(api.Match.RoundEnemies!.Enemies).Name);
        Assert.Contains(api.Match.CovenantBar, c => c is { Id: "solo", Level: 1, Layers: null });
        Assert.Contains(api.Match.CovenantBar, c => c is { Id: "siracusa", Level: 2, Layers: 0 });
        Assert.True(api.Match.Economy is { Money: 5, Level: 1, UpgradeCost: 5, Extra: 2, Next: 13, Rule: "carry" });
        var result = await advice.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(("ok", "规程等级18"), (result.Status, result.Basis));
        Assert.NotEmpty(result.Items);
        api.SetMatchStrategy("band_amiya");
        api.SetRoundEnemy("源石虫", false);
        api.AddIncome("精打细算玩偶", true);
        Assert.Equal(9, api.Match.Economy!.Next);
        send(frame with { Sequence = 2, Funds = new(0, 2, 7, 6), Phase = "battle" });
        Assert.Same(result, api.Match.StrategyAdvice);
        Assert.Equal(("band_amiya", "manual"), (api.Match.StrategyId, api.Match.StrategySource));
        Assert.Empty(api.Match.RoundEnemies!.Enemies);
        Assert.Equal(0, api.Match.Economy!.Money);
        send(frame with { Sequence = 3, Round = 2, Funds = null, Layers = null, LocalEnemies = null });
        Assert.Null(api.Match.Economy);
        Assert.Null(api.Match.RoundEnemies);
        send(frame with { Sequence = 4, Round = 2, Funds = new(7, 2, 6, 7), Layers = null, LocalEnemies = null });
        Assert.True(api.Match.Economy is { Round: 2, Extra: 0, Next: 8 });
        api.RemoveIncome(Assert.Single(api.Match.Economy!.Incomes).Id);
        api.SetMatchStrategy(null);
        send(frame with { Sequence = 5, Round = 15, Funds = new(0, 6, null, 11), Layers = null, LocalEnemies = null });
        Assert.Equal("enemy_9035_acspider", api.Match.BossId);
        Assert.Null(api.Match.StrategyId);
        Assert.Empty(api.Match.Economy!.Incomes);
        api.AddIncome("波登可", false);
        send(frame with { MatchId = 2 });
        Assert.Empty(api.Match.Economy!.Incomes);
        Assert.Equal("band_cannot", api.Match.StrategyId);
        Assert.Single(api.Match.RoundEnemies!.Enemies);
        send(new("disconnected", 2, 2));
        Assert.Null(api.Match.Economy);
        Assert.Null(api.Match.StrategyAdvice);
        Assert.Null(api.Match.BossId);
        Assert.Equal(0, screenshots);
        await api.StopLiveAsync();
    }

    [Fact]
    public async Task StrictOptionalEvidenceAndStockFallbackOnlyEnableLiveFeaturesInPassiveMode()
    {
        var api = await Create();
        foreach (var bad in new[] { Snapshot.Replace("prep", "unknown"), Snapshot.Replace("band_cannot", "other"),
            Snapshot.Replace("幽灵鲨", "yan"), Snapshot.Replace("\"hp\":25", "\"hp\":51"),
            Snapshot.Replace("\"level\":2", "\"level\":3"), Snapshot.Replace("\"phase\"", "\"identity\"") })
            Assert.Equal("invalid", api.ReadLiveSnapshot(bad).Status);
        var path = Path.Combine(_root.FullName, "preview.json");
        File.WriteAllText(path, Snapshot);
        var preview = api.ReadReplay(path);
        Assert.Equal("ready", preview.Status);
        Assert.Null(preview.StrategyId);
        Assert.Null(preview.Funds);
        Assert.Null(Assert.Single(preview.Layers!).Level);

        var old = api.ReadLiveSnapshot("""
            {"matchId":1,"mode":"passive","status":"ready","sequence":1,"round":6,"gameVersion":"V3_1","eventTime":1000,
             "fields":{"shop":{"source":"passive","valid":true,"confirmation":"server","value":{
               "state":"open","money":0,"level":6,"upgradeCost":null,"offers":[]}}}}
            """);
        int starts = 0;
        api.EnableLive(() => starts++, pending => pending, send => { send(old); return null; });
        Assert.True(api.Match.Economy is { Money: 0, StartMoney: null, Next: 10, Estimated: true });
        api.AddIncome("波登可", false);
        await api.InvokeAsync("selectMatchSource", [JsonSerializer.SerializeToElement("screenshot")]);
        Assert.Null(api.Match.Economy);
        await api.InvokeAsync("selectMatchSource", [JsonSerializer.SerializeToElement("passive")]);
        Assert.Equal(1, starts);
        Assert.Empty(api.Match.Economy!.Incomes);
        Assert.Equal(6, JsonSerializer.SerializeToElement(api.Match, HostApi.JsonOptions)
            .GetProperty("replayTable").EnumerateObject().Count());
        await api.StopLiveAsync();
    }
}
