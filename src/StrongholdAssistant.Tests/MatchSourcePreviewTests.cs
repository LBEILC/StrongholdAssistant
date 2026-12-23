using System.Text.Json;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public sealed class MatchSourcePreviewTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private string FilePath => Path.Combine(_root.FullName, "state.json");
    private Task<HostApi> Create(string? replay = null) =>
        HostApi.CreateAsync(Path.Combine(AppContext.BaseDirectory, "data"), _root.FullName, replay);
    public void Dispose() => _root.Delete(true);

    private static Task<object?> Select(HostApi api, string mode) =>
        api.InvokeAsync("selectMatchSource", [JsonSerializer.SerializeToElement(mode)]);
    private static async Task<MatchSourceState> State(HostApi api) =>
        Assert.IsType<MatchSourceState>(await api.InvokeAsync("matchSource", []));
    private static async Task<bool> Enabled(HostApi api) =>
        JsonSerializer.SerializeToElement(await api.InvokeAsync("appInfo", []), HostApi.JsonOptions)
            .GetProperty("matchSourcePreview").GetBoolean();

    private const string Sample = """
        {"mode":"passive","matchId":1,"round":2,"status":"ready","sequence":3,"gameVersion":"V3_1_1","eventTime":1000,
         "fields":{
           "opening":{"source":"passive","valid":true,"confirmation":"server","value":{"modeId":"mode_single_18","mapId":"act3autochess_m04"}},
           "bans":{"source":"passive","valid":true,"confirmation":"server","value":["yan","doc"]},
           "enemies":{"source":"passive","valid":true,"confirmation":"server","value":{"scope":"local","items":[{"id":"enemy_1071_dftman","name":"萨卡兹刀兵","count":10}]}},
           "layers":{"source":"passive","valid":true,"confirmation":"server","value":[{"id":"stead","layers":0}]},
           "damage":{"source":"unknown","valid":false,"confirmation":"unknown","value":null}}}
        """;

    [Fact]
    public async Task EntryRequiresIsolatedLocalLaunchAndNeverAcceptsPathsFromWeb()
    {
        Assert.Null(App.ReplayPath(["--no-game"]));
        Assert.Null(App.ReplayPath(["--replay-state", FilePath]));
        Assert.Null(App.ReplayPath(["--no-game", "--replay-state"]));
        Assert.Null(App.ReplayPath(["--no-game", "stronghold://open", "--replay-state", FilePath]));
        Assert.Null(App.ReplayPath(["--check-recognition", "--no-game", "--replay-state", FilePath]));
        Assert.Null(App.ReplayPath(["--no-game", "--replay-state", FilePath, "--replay-state", "other"]));
        var normalProfile = new AssistantProfile(_root.FullName, null);
        Assert.NotEqual(normalProfile.KernelName(""), (normalProfile with { Replay = true }).KernelName(""));
#if DEBUG
        Assert.Equal(FilePath, App.ReplayPath(["--no-game", "--replay-state", FilePath]));
#else
        Assert.Null(App.ReplayPath(["--no-game", "--replay-state", FilePath]));
#endif
        var normal = await Create();
        Assert.False(await Enabled(normal));
        await Assert.ThrowsAsync<ArgumentException>(() => State(normal));
        await Assert.ThrowsAsync<ArgumentException>(() => Select(normal, "passive"));
        var api = await Create(FilePath);
        Assert.True(await Enabled(api));
        Assert.Equal(new("passive", "disconnected"), await State(api));
        await Assert.ThrowsAsync<ArgumentException>(() => Select(api, FilePath));
        await Assert.ThrowsAsync<ArgumentException>(() => api.InvokeAsync("matchSource", [JsonSerializer.SerializeToElement(FilePath)]));
        foreach (string method in new[] { "rescan", "startRosterScan", "runActions", "runPlacement", "recognizeField", "emulatorInstances", "checkUpdate", "setReplayState" })
            await Assert.ThrowsAsync<ArgumentException>(() => api.InvokeAsync(method, []));
        Assert.Equal(new("passive", "disconnected"), await State(api));
    }

    [Fact]
    public async Task FileProjectsConfirmedLocalFieldsAndSeparatesTeamAndBanOptions()
    {
        File.WriteAllText(FilePath, Sample);
        var api = await Create(FilePath);
        Assert.Equal(new("passive", "ready"), await State(api));
        var match = Assert.IsType<MatchInfo>(await api.InvokeAsync("match", []));
        Assert.True(match.Solo);
        Assert.Equal("mode_single_18", match.Mode!.Id);
        Assert.Equal("m04", api.GetMatchState().MapId.Value);
        Assert.Equal(2, api.GetMatchState().Round.Value);
        Assert.Null(api.GetMatchState().Money.Value);
        Assert.Null(match.Economy);
        Assert.Equal("enemy_1071_dftman", Assert.Single(match.RoundEnemies!.Enemies).Id);
        Assert.Equal(2, match.RoundEnemies.Round);
        var layer = Assert.Single(match.CovenantBar);
        Assert.Equal(0, layer.Layers);
        Assert.Null(layer.Level);
        Assert.Equal(2, layer.Round);
        Assert.Equal(2, match.Covenants.Count(c => c.Incomplete));
        Assert.Empty(match.BannedOperators);
        Assert.Empty(match.BanGroups);
        Assert.Null(api.GetMatchState().BannedOperators.Value);
        Assert.False(match.BansScanned);
        var changed = new List<MatchSourceState>();
        api.Changed += (name, data) => { if (name == "matchSource") changed.Add((MatchSourceState)data); };
        await Select(api, "screenshot");
        Assert.Equal(new("screenshot", "waiting"), Assert.Single(changed));
        Assert.Null(api.Match.Mode);
        Assert.Null(api.Match.RoundEnemies);
        Assert.Empty(api.Match.CovenantBar);
        Assert.Null(api.GetMatchState().MapId.Value);
        Assert.DoesNotContain(api.Match.Covenants, c => c.Incomplete);
        File.WriteAllText(FilePath, Sample.Replace("local", "team").Replace("V3_1_1", "V3_1"));
        Assert.Equal(await Select(api, "passive"), changed[^1]);
        Assert.Equal(new("passive", "ready"), await State(api));
        Assert.Null(api.Match.RoundEnemies);
        Assert.Null(api.GetMatchState().Enemies.Value);
        Assert.Single(api.Match.Replay!.TeamEnemies!.Enemies);

        await Select(api, "screenshot");
        File.WriteAllText(FilePath, """
            {"mode":"passive","matchId":2,"round":null,"status":"ready","sequence":1,"gameVersion":"V3_1","eventTime":2000,
             "fields":{"banOptions":{"source":"passive","valid":true,"confirmation":"server","value":[["yan","doc"]]}}}
            """);
        await Select(api, "passive");
        Assert.Single(api.Match.Replay!.BanOptions!);
        Assert.Empty(api.Match.Covenants);
        Assert.Null(api.Match.Mode);
        Assert.Null(api.Match.Replay.TeamEnemies);
        Assert.Null(api.GetMatchState().Covenants.Value);
        Assert.Empty(api.Match.BannedOperators);
        Assert.Empty(api.History());
        Assert.False(File.Exists(Path.Combine(_root.FullName, "history.json")));
    }

    [Fact]
    public async Task InvalidAndIncompatibleDataNeverStartScreenshots()
    {
        var api = await Create();
        int screenshots = 0;
        api.EnablePreview(send => send(api.ReadReplay(FilePath)), _ => ++screenshots);
        foreach (var invalid in new[] { "{}", "{", Sample + "\n" + Sample, Sample.Replace("act3autochess_", ""),
            Sample.Replace("m04", "m99"), Sample.Replace("mode_single_18", "mode_bad"), Sample.Replace("stead", "bogus"),
            Sample.Replace("1071", "1072"), Sample.Replace("local", "unknown"), Sample.Replace("server", "reported"),
            Sample.Replace("passive", "screenshot"), Sample.Replace("\"round\":2", "\"round\":null"),
            Sample.Replace("\"layers\":0", "\"layers\":-1"), Sample.Replace("\"mode\":", "\"schema\":9,\"mode\":") })
        {
            File.WriteAllText(FilePath, invalid);
            Assert.Equal("invalid", api.ReadReplay(FilePath).Status);
        }
        Assert.Equal("invalid", api.ReadReplay(@"\\server\share\state.json").Status);
        Assert.Equal("invalid", api.ReadReplay("https://invalid.example/state.json").Status);
        File.WriteAllText(FilePath, Sample.Replace("V3_1_1", "future"));
        Assert.Equal("incompatible", api.ReadReplay(FilePath).Status);
        using var locked = File.Open(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal("disconnected", api.ReadReplay(FilePath).Status);
        Assert.Equal(0, screenshots);
    }

    [Fact]
    public async Task EachSelectedSourceAloneHandlesFailuresPartialFramesAndOldCallbacks()
    {
        var api = await Create();
        var passive = new List<Action<ReplayFrame>>();
        var screenshot = new List<Action<ReplayFrame>>();
        api.EnablePreview(passive.Add, screenshot.Add);
        foreach (var reason in new[] { "disconnected", "invalid", "incompatible" })
        {
            foreach (var mode in new[] { "passive", "screenshot" })
            {
                var active = mode == "passive" ? passive : screenshot;
                var other = mode == "passive" ? screenshot : passive;
                int calls = other.Count;
                await Select(api, mode);
                var apply = active[^1];
                apply(new("ready", 1, 1, 1, Bans: ["yan"]));
                Assert.Contains(api.Match.Covenants, c => c.Id == "yan" && c.Incomplete);
                apply(new("ready", 1, 2, 1));
                Assert.Empty(api.Match.Covenants);
                Assert.Null(api.Match.RoundEnemies);
                apply(new(reason, 1));
                apply(new("ready", 1, 3, 1, Bans: ["doc"]));
                Assert.Equal(new(mode, reason), await State(api));
                Assert.Null(api.Match.Replay);
                Assert.DoesNotContain(api.Match.Covenants, c => c.Incomplete);
                Assert.Equal(0, other.Count - calls);
            }
        }
    }

    [Fact]
    public async Task OldSettingsRepeatRestartAndSwitchFailuresKeepOnlyExplicitSelection()
    {
        string settings = Path.Combine(_root.FullName, "settings.json");
        File.WriteAllText(settings, """
            {"matchSource":"screenshot","routeHotkeyMigrated":true,"cloudSync":{"enabled":true,"deleted":[]},
             "control":{"enabled":true,"consent":1,"api":true},"autoCheckUpdate":true}
            """);
        File.WriteAllText(FilePath, Sample);
        var api = await Create(FilePath);
        Assert.False(api.Settings.CloudSync.Enabled || api.Settings.Control.Enabled || api.Settings.Control.Api || api.Settings.AutoCheckUpdate);
        Assert.Equal(new("passive", "ready"), await State(api));
        var oldSettings = File.ReadAllText(settings);
        string selection = Path.Combine(_root.FullName, "match-source.json");
        Directory.CreateDirectory(selection);
        await Assert.ThrowsAnyAsync<IOException>(() => Select(api, "screenshot"));
        Assert.Equal(new("passive", "ready"), await State(api));
        Assert.NotNull(api.Match.Mode);
        Directory.Delete(selection);
        await Select(api, "screenshot");
        Assert.Equal(oldSettings, File.ReadAllText(settings));
        int passive = 0, screenshot = 0;
        var second = await Create();
        second.EnablePreview(_ => ++passive, _ => ++screenshot);
        await Select(second, "screenshot");
        Assert.Equal((0, 1), (passive, screenshot));
        Assert.Equal(new("screenshot", "waiting"), await State(second));
        await Select(second, "passive");
        await Select(second, "passive");
        Assert.Equal((1, 1), (passive, screenshot));
        Assert.Equal(new("passive", "ready"), await State(await Create(FilePath)));
        Assert.False(await Enabled(await Create()));
    }

    [Fact]
    public async Task LateWaitingFrameCannotEraseBoardAfterVersionIsKnown()
    {
        var api = await Create();
        File.WriteAllText(FilePath, """
            {"mode":"passive","matchId":1,"status":"waiting","sequence":2,"fields":{}}
            """);
        var waiting = api.ReadReplay(FilePath);
        File.WriteAllText(FilePath, Sample);
        var ready = api.ReadReplay(FilePath) with { Board = [] };
        Action<ReplayFrame> send = null!;
        int screenshots = 0;
        api.EnablePreview(publish => send = publish, _ => ++screenshots);
        send(waiting);
        Assert.Equal(new("passive", "waiting"), await State(api));
        send(ready);
        var match = api.Match;
        Assert.Empty(match.ReplayTable!.Board!);
        send(waiting);
        Assert.Same(match, api.Match);
        Assert.Equal(new("passive", "ready"), await State(api));

        // 新局可以从等待开始。先前帧序的就绪结果即使更晚抵达，也不能提前显示。
        send(waiting with { MatchId = 2 });
        Assert.Null(api.Match.ReplayTable);
        send(ready with { MatchId = 2, Sequence = 1 });
        Assert.Equal(new("passive", "waiting"), await State(api));
        send(ready with { MatchId = 2 });
        Assert.Equal(2, api.Match.ReplayTable!.MatchId);
        Assert.Equal(0, screenshots);
    }

    [Fact]
    public async Task LateFramesCannotUndoManualChangesSwitchesFailuresOrReset()
    {
        File.WriteAllText(FilePath, Sample);
        var api = await Create();
        var passive = new List<Action<ReplayFrame>>();
        var screenshot = new List<Action<ReplayFrame>>();
        api.EnablePreview(passive.Add, screenshot.Add);
        var first = api.ReadReplay(FilePath);
        var send = Assert.Single(passive);
        send(first);
        await Select(api, "passive");
        Assert.Single(passive);
        Assert.Empty(screenshot);
        api.SetCovenantIncomplete("yan", false);
        api.SetOperatorBanned("凯尔希", true);
        api.SetRoundEnemy("萨卡兹刀兵", false);
        api.SetRoundEnemy("源石虫", true);
        var strategy = api.Catalog.GetProperty("strategies")[0].GetProperty("id").GetString();
        api.SetMatchStrategy(strategy);
        send(first with { Sequence = 4 });
        Assert.Equal("源石虫", Assert.Single(api.Match.RoundEnemies!.Enemies).Name);
        await Select(api, "screenshot");
        Assert.Single(passive);
        Assert.Null(api.Match.RoundEnemies);
        var screen = Assert.Single(screenshot);
        screen(new("ready", 1, 1, 2, Bans: ["kjerag"]));
        Assert.Empty(api.Match.RoundEnemies!.Removed);
        Assert.Equal("源石虫", Assert.Single(api.Match.RoundEnemies.Enemies).Name);
        Assert.Contains(api.Match.Covenants, c => c.Id == "kjerag" && c.Incomplete);
        Assert.DoesNotContain(api.Match.Covenants, c => c.Id == "doc" && c.Incomplete);
        Assert.Empty(api.Match.CovenantBar);
        await Select(api, "passive");
        passive[1](first);
        var current = api.Match;
        send(first with { MatchId = 7 });
        screen(new("invalid"));
        Assert.Same(current, api.Match);
        Assert.Equal("凯尔希", Assert.Single(current.BannedOperators));
        Assert.Equal(strategy, current.StrategyId);
        Assert.False(current.Covenants.Single(c => c.Id == "yan").Incomplete);
        Assert.Equal("源石虫", Assert.Single(current.RoundEnemies!.Enemies).Name);
        Assert.Equal("萨卡兹刀兵", Assert.Single(current.RoundEnemies.Removed).Name);
        api.SetRoundEnemy("萨卡兹刀兵", true);
        Assert.Equal("萨卡兹刀兵", api.Match.RoundEnemies!.Enemies[0].Name);
        Assert.Empty(api.Match.RoundEnemies.Removed);
        passive[1](new("ready", 1, 4, 3));
        Assert.Null(api.Match.RoundEnemies);
        Assert.Empty(api.Match.CovenantBar);
        passive[1](first with { Sequence = 9 });
        Assert.Null(api.Match.RoundEnemies);
        passive[1](new("ready", 2, 1, 1));
        Assert.Empty(api.Match.BannedOperators);
        Assert.Null(api.Match.StrategyId);
        Assert.Null(api.GetMatchState().Covenants.Value);
        passive[1](first);
        Assert.Equal(1, api.GetMatchState().Round.Value);
        passive[1](new("disconnected"));
        passive[1](first with { MatchId = 3 });
        Assert.Equal(new("passive", "disconnected"), await State(api));
        Assert.Single(screenshot);
        await Select(api, "screenshot");
        screenshot[1](new("invalid"));
        screenshot[1](new("ready", 3, 2, 2));
        Assert.Equal(new("screenshot", "invalid"), await State(api));
        Assert.Equal(2, passive.Count);
        await Select(api, "passive");
        passive[2](first with { MatchId = 3 });
        await api.ResetMatchAsync();
        passive[2](first with { MatchId = 4 });
        Assert.Equal(new("passive", "waiting"), await State(api));
        Assert.Null(api.Match.Replay);
        Assert.Empty(api.Match.CovenantBar);
    }
}
