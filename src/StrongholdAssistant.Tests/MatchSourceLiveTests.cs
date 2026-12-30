using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows.Threading;
using ASPAssistant.Core.Models;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public sealed class MatchSourceLiveTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private Task<HostApi> Create(string? preview = null) =>
        HostApi.CreateAsync(Path.Combine(AppContext.BaseDirectory, "data"), _root.FullName, preview);
    public void Dispose() => _root.Delete(true);

    private static async Task<MatchSourceState> Select(HostApi api, string mode) =>
        Assert.IsType<MatchSourceState>(await api.InvokeAsync("selectMatchSource", [JsonSerializer.SerializeToElement(mode)]));
    private static async Task<MatchSourceState> State(HostApi api) =>
        Assert.IsType<MatchSourceState>(await api.InvokeAsync("matchSource", []));
    private static async Task<(bool Live, bool Preview)> Capabilities(HostApi api)
    {
        var info = JsonSerializer.SerializeToElement(await api.InvokeAsync("appInfo", []), HostApi.JsonOptions);
        return (info.GetProperty("matchSourceLive").GetBoolean(), info.GetProperty("matchSourcePreview").GetBoolean());
    }

    private sealed class Subscription(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    private static readonly ReplayFrame Ready = new("ready", 1, 3, 2, "V3_1_1", Mode: new("mode_single_18", "规程等级18"),
        MapId: "m04", Bans: ["yan"], LocalEnemies: new(2, "now", [new("enemy_1071_dftman", "萨卡兹刀兵")]),
        Layers: [new("stead", null, 0, 2, "now")], Board: [], Bench: new([], []), Shop: new ReplayClosedShop { State = "closed" });

    [Fact]
    public async Task LiveDefaultsToPassiveAndKeepsProfileFeaturesWithoutCallingScreenshotOrControl()
    {
        var api = await Create();
        Assert.Equal((false, false), await Capabilities(api));
        Assert.Equal((false, true), await Capabilities(await Create(Path.Combine(_root.FullName, "absent.json"))));
        int starts = 0, reads = 0, control = 0, hotkeys = 0;
        api.ReadInformation = () => { reads++; throw new InvalidOperationException(); };
        api.ReadCurrentField = () => { reads++; throw new InvalidOperationException(); };
        api.ReadOpeningMode = () => { reads++; throw new InvalidOperationException(); };
        api.Changed += (name, _) => { if (name == "fieldHotkey") hotkeys++; };
        api.EnableLive(() => starts++, pending => pending, _ => null);
        Assert.Equal((true, false), await Capabilities(api));
        Assert.Equal(new("passive", "waiting"), await State(api));
        api.SaveSettings(api.Settings with { AutoCheckUpdate = true, PlazaNotices = true,
            Control = new(true, ControlSettings.ConsentVersion, External: true) });
        Assert.True(api.Settings.AutoCheckUpdate && api.Settings.PlazaNotices && api.Settings.Control.Enabled);
        Assert.NotNull(await api.InvokeAsync("catalog", []));
        Assert.NotNull(await api.InvokeAsync("roster", []));
        Assert.Empty(Assert.IsType<MatchRecord[]>(await api.InvokeAsync("history", [])));
        // 允许独立的物资调配入口，未注入读取器时仅报告尚未就绪。
        await Assert.ThrowsAsync<InvalidOperationException>(() => api.InvokeAsync("startRosterScan", []));
        api.UpdateConnection(new("connected", "1920×1080"));
        api.PublishFieldHotkey();
        await api.HandleOpeningAsync(true);
        await Assert.ThrowsAsync<RecognitionException>(() => api.RecordInformationAsync());
        await Assert.ThrowsAsync<RecognitionException>(() => api.RecognizeFieldAsync());
        foreach (var method in new[] { "rescan", "recognizeField", "runActions", "runPlacement", "confirmStep" })
            await Assert.ThrowsAsync<ArgumentException>(() => api.InvokeAsync(method, []));
        foreach (var path in new[] { "field", "turn", "page", "screenshot", "actions", "placement/run", "field/recognize", "resume" })
        {
            var error = await Assert.ThrowsAsync<LocalApiError>(() => api.RouteLocalAsync(
                path is "page" or "screenshot" or "turn" or "field" ? "GET" : "POST", new Uri("http://localhost/v1/" + path), [],
                CancellationToken.None, (_, _, _) => { control++; throw new InvalidOperationException(); }));
            Assert.Equal(403, error.Status);
        }
        Assert.Equal((0, 0, 0, 0), (starts, reads, control, hotkeys));
        Assert.Equal(new("passive", "waiting"), await State(api));
        await api.StopLiveAsync();
    }

    [Fact]
    public async Task MonitorAndVersionFailuresStayPassiveUntilManualSwitchAndIgnoreLateCallbacks()
    {
        var api = await Create();
        var pipes = new List<Action<ReplayFrame>>();
        int screenshots = 0;
        api.EnableLive(() => screenshots++, pending => pending, publish => { pipes.Add(publish); return null; });
        var first = Assert.Single(pipes);
        first(Ready);
        var version = api.ReadLiveSnapshot("""
            {"mode":"passive","status":"ready","matchId":1,"sequence":4,"eventTime":1000,"gameVersion":"future","fields":{}}
            """);
        Assert.Equal(BattleStage.GameVersion, version.FailureStage);
        first(version);
        Assert.Equal(new("passive", "incompatible"), await State(api));
        Assert.Null(api.Match.ReplayTable);
        var failure = LiveBattle.Failure(new EntryPointNotFoundException(), BattleStage.Monitor);
        first(failure);
        Assert.Equal(new("passive", "componentUnavailable"), await State(api));
        await api.ResetMatchAsync();
        Assert.Equal(new("passive", "componentUnavailable"), await State(api));
        Assert.False(api.ScreenshotsAllowed);
        Assert.Equal(0, screenshots);

        Assert.Equal(new("screenshot", "waiting"), await Select(api, "screenshot"));
        Assert.Equal(1, screenshots);
        first(failure);
        first(Ready with { MatchId = 2 });
        Assert.Equal(new("screenshot", "waiting"), await State(api));
        Assert.Null(api.Match.ReplayTable);
        Assert.Equal(new("passive", "waiting"), await Select(api, "passive"));
        pipes[1](Ready);
        first(failure);
        first(version);
        Assert.Equal(new("passive", "ready"), await State(api));
        Assert.NotNull(api.Match.ReplayTable);
        Assert.Equal(1, screenshots);
        await api.StopLiveAsync();
    }

    [Fact]
    public void OnlyMissingMonitorComponentsReportComponentUnavailable()
    {
        Assert.Equal("componentUnavailable", LiveBattle.Failure(new DllNotFoundException(), BattleStage.Monitor).Status);
        Assert.Equal("componentUnavailable", LiveBattle.Failure(new EntryPointNotFoundException(), BattleStage.Monitor).Status);
        Assert.Equal("disconnected", LiveBattle.Failure(new DllNotFoundException(), BattleStage.Connection).Status);
        Assert.Equal("disconnected", LiveBattle.Failure(new InvalidOperationException(), BattleStage.Decode).Status);
        Assert.Equal("denied", LiveBattle.Failure(new UnauthorizedAccessException(), BattleStage.Monitor).Status);
    }

    [Fact]
    public async Task ReconnectAndNextMatchAcceptNewFramesWithoutLeakingPriorEdits()
    {
        var api = await Create();
        var states = new List<MatchSourceState>();
        api.Changed += (name, data) => { if (name == "matchSource") states.Add((MatchSourceState)data); };
        Action<ReplayFrame> send = null!;
        int starts = 0;
        api.EnableLive(() => starts++, pending => pending, publish => { send = publish; return null; });
        send(Ready);
        Assert.Equal("closed", api.Match.ReplayTable!.Shop!.State);
        Assert.Equal(0, Assert.Single(api.Match.CovenantBar).Layers);
        api.SetCovenantIncomplete("yan", false);
        api.SetOperatorBanned("凯尔希", true);
        api.SetRoundEnemy("萨卡兹刀兵", false);
        api.SetRoundEnemy("源石虫", true);
        send(Ready with { Sequence = 4 });
        Assert.False(api.Match.Covenants.Single(c => c.Id == "yan").Incomplete);
        Assert.Equal("源石虫", Assert.Single(api.Match.RoundEnemies!.Enemies).Name);
        send(new("waiting", 1, 2));
        Assert.Equal("ready", states[^1].Status);
        send(Ready with { Sequence = 5, Round = 3, LocalEnemies = null, Board = null, Shop = null });
        Assert.Null(api.Match.RoundEnemies);
        Assert.Null(api.Match.ReplayTable!.Board);
        Assert.Null(api.Match.ReplayTable.Shop);
        Assert.Equal("凯尔希", Assert.Single(api.Match.BannedOperators));
        long match = 1;
        foreach (string reason in new[] { "disconnected", "invalid", "incompatible", "waiting" })
        {
            send(new(reason, match, 6));
            Assert.Equal(new("passive", reason), states[^1]);
            Assert.Null(api.Match.ReplayTable);
            Assert.Null(api.Match.RoundEnemies);
            Assert.Null(api.Board());
            Assert.Empty(api.Match.CovenantBar);
            send(Ready with { MatchId = ++match, Sequence = 1 });
            Assert.Equal(new("passive", "ready"), states[^1]);
            Assert.Equal(match, api.Match.ReplayTable!.MatchId);
            Assert.Empty(api.Match.BannedOperators);
            Assert.True(api.Match.Covenants.Single(c => c.Id == "yan").Incomplete);
            send(Ready with { MatchId = match - 1, Sequence = 100 });
            Assert.Equal(match, api.Match.ReplayTable.MatchId);
        }
        send(new("invalid"));
        send(Ready with { MatchId = match });
        Assert.Equal("ready", (await State(api)).Status);
        await api.ResetMatchAsync();
        send(Ready with { MatchId = match, Sequence = 9 });
        Assert.Null(api.Match.ReplayTable);
        send(Ready with { MatchId = match + 1 });
        Assert.Equal(match + 1, api.Match.ReplayTable!.MatchId);
        Assert.Equal(0, starts);
        Assert.Empty(api.History());
        await api.StopLiveAsync();
    }

    [Fact]
    public async Task SwitchingDrainsRecognitionAndRejectsStaleCallbacksEvenAfterSwitchingBack()
    {
        var api = await Create();
        var calls = new List<string>();
        var pipes = new List<Action<ReplayFrame>>();
        int hotkeys = 0;
        api.Changed += (name, _) => { if (name == "fieldHotkey") hotkeys++; };
        api.EnableLive(() => calls.Add("start"), async pending => { await pending; calls.Add("stop"); }, publish =>
        {
            pipes.Add(publish);
            calls.Add("subscribe");
            return new Subscription(() => { calls.Add("dispose"); publish(Ready with { MatchId = 99 }); });
        });
        var first = Assert.Single(pipes);
        first(Ready);
        api.SetOperatorBanned("凯尔希", true);
        await Select(api, "screenshot");
        Assert.Equal(new("screenshot", "waiting"), await Select(api, "screenshot"));
        Assert.Null(api.Match.ReplayTable);
        Assert.Null(api.Board());
        Assert.Empty(api.Match.BannedOperators);
        first(Ready);
        api.PublishFieldHotkey();
        Assert.Equal(1, hotkeys);
        api.UpdateConnection(new("connected"));
        api.UpdateConnection(new("searching"));
        Assert.Equal(new("screenshot", "disconnected"), await State(api));
        api.UpdateConnection(new("connected"));
        Assert.Equal(new("screenshot", "waiting"), await State(api));
        api.ReadInformation = () => Task.FromResult((api.Match with { BossId = "enemy_9021_acduml" }, new[] { "佩佩" }));
        await api.InvokeAsync("rescan", []);
        Assert.Equal(new("screenshot", "ready"), await State(api));
        Assert.Contains("佩佩", api.Match.BannedOperators);
        api.ObserveEconomy(new(4, 20, 2, 5, true));
        api.ObserveEconomy(new(4, 20, 2, 5, true));
        Assert.Equal(20, api.GetMatchState().Money.Value);
        var waiting = api.RouteLocalAsync("GET", new Uri("http://localhost/v1/turn?wait=30"), [],
            CancellationToken.None, (_, _, _) => throw new InvalidOperationException());
        var late = new TaskCompletionSource<(MatchInfo, string[])>(TaskCreationOptions.RunContinuationsAsynchronously);
        api.ReadInformation = () => late.Task;
        var reading = api.RecordInformationAsync();
        var switching = Select(api, "passive");
        Assert.False(switching.IsCompleted);
        Assert.Single(pipes);
        late.SetResult((api.Match with { BossId = "late" }, ["凯尔希"]));
        await reading;
        Assert.Equal(new("passive", "waiting"), await switching);
        Assert.Equal(new[] { "subscribe", "dispose", "start", "stop", "subscribe" }, calls);
        Assert.Equal(409, (await Assert.ThrowsAsync<LocalApiError>(() => waiting)).Status);
        Assert.Single(api.History());
        Assert.Null(api.GetMatchState().Money.Value);
        Assert.Null(api.Match.BossId);
        Assert.Empty(api.Match.BannedOperators);
        Assert.Null(api.Field);
        Assert.Null(api.Placement);
        api.PublishFieldHotkey();
        Assert.Equal(1, hotkeys);
        pipes[1](Ready);
        first(new("invalid"));
        Assert.Equal("ready", (await State(api)).Status);
        await api.StopLiveAsync();
        var current = api.Match;
        pipes[1](Ready with { MatchId = 20 });
        Assert.Same(current, api.Match);
        Assert.Equal("dispose", calls[^1]);
    }

    [Fact]
    public async Task WriteFailureKeepsActivePipeAndRestartReadsOnlyTheChosenProfile()
    {
        var api = await Create();
        int starts = 0, stops = 0, subscriptions = 0, disposed = 0;
        void Start(HostApi instance) => instance.EnableLive(() => starts++, async pending =>
        {
            await pending;
            stops++;
        }, publish =>
        {
            subscriptions++;
            publish(Ready);
            return new Subscription(() => disposed++);
        });
        Start(api);
        string file = Path.Combine(_root.FullName, "match-source.json");
        Directory.CreateDirectory(file);
        await Assert.ThrowsAnyAsync<IOException>(() => Select(api, "screenshot"));
        Assert.Equal(new("passive", "ready"), await State(api));
        Assert.NotNull(api.Match.ReplayTable);
        Assert.Equal((1, 0, 0), (subscriptions, disposed, starts));
        Directory.Delete(file);
        await Select(api, "screenshot");
        await api.StopLiveAsync();
        Assert.Equal((1, 1, 1, 1), (subscriptions, disposed, starts, stops));
        var other = await HostApi.CreateAsync(Path.Combine(AppContext.BaseDirectory, "data"), Path.Combine(_root.FullName, "other"));
        Start(other);
        Assert.Equal(new("passive", "ready"), await State(other));
        await other.StopLiveAsync();
        var restart = await Create();
        Start(restart);
        Assert.Equal(new("screenshot", "waiting"), await State(restart));
        await Select(restart, "passive");
        await restart.StopLiveAsync();
        Assert.Equal((3, 3, 2, 2), (subscriptions, disposed, starts, stops));
        Assert.Equal("\"passive\"", File.ReadAllText(file));
    }

    [Fact]
    public async Task ClosingDuringScreenshotShutdownDoesNotSubscribeAgain()
    {
        var api = await Create();
        int starts = 0, stops = 0, subscriptions = 0;
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.EnableLive(() => starts++, async pending =>
        {
            stops++;
            await pending;
            await drain.Task;
        }, _ => { subscriptions++; return null; });
        await Select(api, "screenshot");
        var switching = Select(api, "passive");
        var closing = api.StopLiveAsync();
        Assert.False(closing.IsCompleted);
        drain.SetResult();
        await Task.WhenAll(switching, closing);
        Assert.Equal((1, 1, 1), (starts, stops, subscriptions));
        Assert.False(api.ScreenshotsAllowed);
    }

    [Fact]
    public void OverlayDropsPendingFadeAndRoutesImmediatelyWithoutShowingWindow()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new OverlayWindow();
                // 隐藏窗口没有客户区尺寸，直接给实际画布一组固定的逻辑坐标。
                var layers = Assert.IsType<System.Windows.Controls.Grid>(window.Content);
                var shop = Assert.Single(layers.Children.OfType<ShopMarkerLayer>());
                shop.Update([new ShopItem { Id = "tracked", IsTracked = true, CardRegion = (.5, .75, .11, .23) }], 1280, 720);
                shop.Update([], 1280, 720);
                var projection = new BoardProjection([((0, 0), (.2, .2)), ((7, 0), (.8, .2)), ((7, 5), (.8, .7)), ((0, 5), (.2, .7))]);
                window.UpdateRoutes(new("m01", 6, true, null, [], [], BoardCamera.Expanded, projection), new(Enabled: true));
                Assert.True(window.HasMarkers && window.HasRoutes);
                window.ClearMatch();
                Assert.False(window.IsVisible || window.HasOverlayContent);
                window.Close();
            }
            catch (Exception error) { failure = error; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
