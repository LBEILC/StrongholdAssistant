using System.Diagnostics;
using System.Reflection;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Placement;
using ASPAssistant.Core.Services;
using StrongholdAssistant.Host;
using Xunit.Abstractions;

namespace StrongholdAssistant.Tests;

public sealed class PlacementRequestTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "StrongholdAssistant.Tests", Guid.NewGuid().ToString("N"));
    private static string Data => Path.Combine(AppContext.BaseDirectory, "data");
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static FieldState Board => new("m10", 5, "first",
        [new("board", 0, 1, 5, "迷迭香", "sprite"), new("board", 0, 2, 2, "折光", "sprite"),
         new("board", 3, 3, 1, "野鬃", "sprite"), new("board", 4, 3, 3, "拉普兰德", "sprite")], []);

    private static void SetBoard(HostApi api, FieldState state)
    {
        var tracker = (FieldTracker)typeof(HostApi).GetField("_fieldTracker", Private)!.GetValue(api)!;
        typeof(FieldTracker).GetProperty("State")!.SetValue(tracker, state);
    }

    private static Task Work(HostApi api) => (Task)typeof(HostApi).GetField("_placementWork", Private)!.GetValue(api)!;
    private static int Generation(HostApi api) => (int)typeof(HostApi).GetField("_placementGeneration", Private)!.GetValue(api)!;
    private static void Request(HostApi api) => typeof(HostApi).GetMethod("SchedulePlacementCore", Private)!.Invoke(api, [true]);

    [Fact]
    public async Task StackingUsesExplicitStageGoalsAndNeverCountsSolo()
    {
        var api = await HostApi.CreateAsync(Data, _directory);
        api.SaveSettings(api.Settings with { PlacementGoal = "layers" });
        var lineup = await api.SaveLineupAsync(new("", "目标", [new("迷迭香")], "user", null, default)
        {
            Goals = [new("deput", 1)],
            Stages = [new("前期", 1, 6, [new("preci", 1)], [], [])]
        });
        SetBoard(api, Board);
        async Task<string[]> Layers(string label, SessionDto? session)
        {
            var timer = Stopwatch.StartNew();
            if (session is null) Request(api);
            else await api.SaveSessionAsync(session);
            await Work(api);
            var plan = api.Placement!;
            output.WriteLine($"{label} {timer.ElapsedMilliseconds} ms {string.Join(", ", plan.Recommended!.Layers.Select(l => $"{l.Covenant} +{l.Layers}"))}");
            Assert.Equal(plan.Current!.Layers, plan.Recommended.Layers);
            return plan.Recommended.Layers.Select(l => l.Covenant).Order().ToArray();
        }
        var any = await Layers("无目标", null);
        var precise = await Layers("目标精准", new(lineup.Id, [], []));
        var helper = await Layers("目标助力", new(lineup.Id, [], []) { Stage = 1 });
        Assert.Equal(["preci"], precise);
        Assert.Equal(["deput"], helper);
        Assert.Equal(["deput", "preci"], any);
    }

    [Fact]
    public async Task ManualRequestsReuseEquivalentSnapshotsAndSwitchGoals()
    {
        var api = await HostApi.CreateAsync(Data, _directory);
        Assert.False(api.Settings.FieldAuto);
        var published = new List<PlacementResult?>();
        api.Changed += (kind, value) => { if (kind == "placement") published.Add((PlacementResult?)value); };
        var timer = Stopwatch.StartNew();
        var board = Board;
        SetBoard(api, board);
        int initial = Generation(api);
        Request(api);
        for (int i = 0; i < 4; i++)
        {
            SetBoard(api, board with { UpdatedAt = $"same{i}", Units = board.Units.Reverse().Select(u => u with { Status = "auto" }).ToArray() });
            Request(api);
        }
        await Work(api);
        int starts = Generation(api) - initial;
        var first = api.Placement!;
        output.WriteLine($"连续 5 次启动 {starts} 次，{first.Goal} {timer.ElapsedMilliseconds} ms");
        Assert.Equal("same3", first.BasedOn);
        timer.Restart();
        SetBoard(api, board with { UpdatedAt = "again" });
        Request(api);
        await Work(api);
        var reused = api.Placement!;
        output.WriteLine($"已完成后重试 {timer.ElapsedMilliseconds} ms，累计启动 {Generation(api) - initial} 次");
        // 后台商店建议读取了另一份状态，没有把它推送给小棋盘。
        SetBoard(api, board with { UpdatedAt = "shop", Units = [board.Units[0]] });
        foreach (string goal in new[] { "leak", "balanced" })
        {
            timer.Restart();
            api.SaveSettings(api.Settings with { PlacementGoal = goal });
            // 保存无关的设置或快捷键不能取消计算。
            api.SaveSettings(api.Settings with { ShopMarkers = !api.Settings.ShopMarkers });
            api.SaveHotkey(api.Settings.ToggleHotkey);
            await Work(api);
            output.WriteLine($"切换 {goal} {timer.ElapsedMilliseconds} ms，返回 {api.Placement?.Goal}");
            Assert.Equal(goal, api.Placement!.Goal);
            Assert.Equal("again", api.Placement.BasedOn);
            Assert.Equal(board.Units.Length, api.Placement.Moves.Length);
        }
        Assert.Equal(1, starts);
        Assert.Equal("again", reused.BasedOn);
        Assert.Equal(first.ComputedAt, reused.ComputedAt);
        Assert.Equal(initial + 3, Generation(api));
        Assert.Equal(["balanced", "balanced", "leak", "balanced"], published.Select(p => p!.Goal));
        Assert.Same(reused, published[1]);
    }

    [Fact]
    public async Task NewBoardCancelsPreviousWorkAndRejectsLateResultsEvenAfterReset()
    {
        var api = await HostApi.CreateAsync(Data, _directory);
        var board = Board;
        var published = new List<OverlayPlacementPlan?>();
        api.PlacementOverlayChanged += published.Add;
        SetBoard(api, board);
        Request(api);
        var first = Work(api);
        int generation = Generation(api);
        var token = ((CancellationTokenSource)typeof(HostApi).GetField("_placementStop", Private)!.GetValue(api)!).Token;
        var publish = typeof(HostApi).GetMethod("PublishPlacement", Private)!;
        var late = new PlacementResult("first", "late", "balanced", [], 0, [], null, null, []);
        SetBoard(api, board with { UpdatedAt = "changed", Units = [board.Units[0] with { Elite = true }] });
        Request(api);
        Assert.True(token.IsCancellationRequested);
        await Task.WhenAll(first, Work(api));
        Assert.Equal(generation + 1, Generation(api));
        publish.Invoke(api, [late, generation, null]);
        Assert.Equal("changed", Assert.Single(published)!.BasedOn);
        Assert.Equal("changed", api.Placement!.BasedOn);
        Assert.Single(api.Placement.Moves);
        typeof(HostApi).GetMethod("ResetPlacement", Private)!.Invoke(api, [true]);
        publish.Invoke(api, [late, generation + 1, null]);
        Assert.Null(api.Placement);
        Assert.Equal(2, published.Count);
        Assert.Null(published.Last());
    }

    [Fact]
    public async Task OnlySameRoundEnemyNamesNarrowSimulatedStreams()
    {
        var api = await HostApi.CreateAsync(Data, _directory);
        var streams = (await PlacementAdapter.LoadAsync(Data)).RoundStreams(5, null, false, [], null);
        var group = streams.Single(s => s.Label == "特异·拳师囚犯");
        var names = group.Spawns.Select(s => s.Profile.Name).Distinct().ToArray();
        api.ApplyRoundEnemies(4, names);
        SetBoard(api, Board);
        Request(api);
        await Work(api);
        Assert.True(api.Placement!.Recommended!.Streams.Length > 1);
        int before = Generation(api);
        api.ApplyRoundEnemies(5, names);
        api.ApplyRoundEnemies(5, names.Reverse());
        api.ApplyCovenantBar([new("solo", 1, null)], 5);
        await Work(api);
        Assert.Equal(before + 1, Generation(api));
        Assert.Equal(group.Label, Assert.Single(api.Placement!.Recommended!.Streams).Label);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
