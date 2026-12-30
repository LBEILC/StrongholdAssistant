using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Placement;
using ASPAssistant.Core.Services;
using StrongholdAssistant.Host;
using Xunit.Abstractions;

namespace StrongholdAssistant.Tests;

public sealed class PlacementPreviewTests(ITestOutputHelper output) : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private static string Data => Path.Combine(AppContext.BaseDirectory, "data");
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    public void Dispose() => _root.Delete(true);

    private static Task Work(HostApi api) => (Task)typeof(HostApi).GetField("_placementWork", Private)!.GetValue(api)!;
    private static object Gate(HostApi api) => typeof(HostApi).GetField("_placementGate", Private)!.GetValue(api)!;
    private static string Json(object? value) => JsonSerializer.Serialize(value, HostApi.JsonOptions);
    private static async Task<PlacementPreview> Preview(HostApi api, PlacementResult plan, params PlacementEdit[] moves) =>
        Assert.IsType<PlacementPreview>(await api.InvokeAsync("previewPlacement",
            [JsonSerializer.SerializeToElement(new { plan.BasedOn, plan.ComputedAt, moves }, HostApi.JsonOptions)]));

    private static void Failed(PlacementPreview result)
    {
        Assert.Null(result.Outcome);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    private static ReplayBoardUnit Piece(int col, int row, string id, int tier, int order, string? facing) => new()
    {
        Zone = "board", Col = col, Row = row, CharId = id, Facing = facing, Tier = tier,
        ChessId = $"chess_char_{tier}_{order:00}_a", Elite = false, Equipment = []
    };

    [Fact]
    public async Task LiveFacingAffectsCurrentAndSparsePreviewUntilMatchOrSourceChanges()
    {
        var api = await HostApi.CreateAsync(Data, _root.FullName);
        int starts = 0, reads = 0;
        api.ReadCurrentField = () => { reads++; throw new InvalidOperationException(); };
        Action<ReplayFrame> send = null!;
        api.EnableLive(() => starts++, pending => pending, publish => { send = publish; return null; });
        var shark = Piece(2, 0, "char_143_ghost", 1, 3, "right");
        var frame = new ReplayFrame("ready", 1, 1, 5, "V3_1_1", "2026-12-01T00:00:00Z",
            new("mode_single_20", "规程等级20"), "m02", Layers: [new("egir", 1, 42, 5, "2026-12-01T00:00:00Z")],
            Board: [shark, shark with { Col = 0, Facing = "up" }, Piece(3, 0, "char_328_cammou", 1, 9, null),
                Piece(0, 2, "char_4137_udflow", 3, 10, "left"), Piece(3, 3, "char_263_skadi", 3, 11, "down")],
            Bench: new([], []));
        send(frame);
        await Work(api);
        var first = Assert.IsType<PlacementResult>(api.Placement);
        var cell = new FieldCell("board", 2, 0);
        Assert.Equal("right", api.Field!.Units.Single(u => u.Cell == cell).Facing);
        Assert.Contains("没读到的朝向按最好的算", first.Assumptions);
        var same = await Preview(api, first);
        Assert.Null(same.Error);
        Assert.Equal(Json(first.Current), Json(same.Outcome));
        var left = await Preview(api, first, new PlacementEdit(cell, cell, "left"));
        static double Layers(PlacementOutcome? outcome) => Assert.Single(outcome!.Layers, l => l.Covenant == "egir").Layers;
        output.WriteLine($"幽灵鲨朝右 +{Layers(first.Current)}，朝左 +{Layers(left.Outcome)}");
        Assert.Equal(Layers(first.Current) - 1, Layers(left.Outcome));
        Assert.DoesNotContain(left.Outcome!.Layers, l => l.Layers == 0);
        var other = new FieldCell("board", 0, 0);
        Assert.Equal(Layers(first.Current), Layers((await Preview(api, first, new PlacementEdit(other, other, "left"))).Outcome));

        // 只改变朝向，时间戳也不变。重算期间仍可读到的旧推荐不能再推演。
        send(frame with { Sequence = 2, Board = [shark with { Facing = "left" }, .. frame.Board!.Skip(1)] });
        Failed(await Preview(api, first));
        await Work(api);
        var second = api.Placement!;
        Assert.NotEqual(first.ComputedAt, second.ComputedAt);
        Assert.Equal(Json(left.Outcome), Json(second.Current));
        Failed(await Preview(api, first));
        // 卡达是唯一没读到朝向的人。固定卡达时省略幽灵鲨保留现场，显式 null 才有自动优化。
        var card = new FieldCell("board", 3, 0);
        var pin = new PlacementEdit(card, card, "down");
        var fixedAll = await Preview(api, second, pin);
        Assert.Null(fixedAll.Error);
        Assert.DoesNotContain(fixedAll.Assumptions, s => s.Contains("朝向"));
        var auto = await Preview(api, second, pin, new PlacementEdit(cell, cell, null));
        Assert.Contains("自动朝向按最好的算", auto.Assumptions);
        Assert.Equal(0, starts);
        send(frame with { MatchId = 2 });
        Failed(await Preview(api, second));
        await Work(api);
        var next = api.Placement!;
        Task<PlacementPreview> pending;
        Task<object?> switching;
        // 暂挡后台返回，确保切源和下一次请求在结果交付前发生，不依赖模拟耗时。
        lock (Gate(api))
        {
            pending = Preview(api, next, new PlacementEdit(cell, cell, null));
            switching = api.InvokeAsync("selectMatchSource", [JsonSerializer.SerializeToElement("screenshot")]);
        }
        await switching;
        Failed(await pending);
        Failed(await Preview(api, next));
        Assert.Equal(1, starts);
        Assert.Equal(0, reads);
        await api.StopLiveAsync();
    }

    [Fact]
    public async Task ReservesSkippedUnitsAndSummonsAndValidatesFinalLayout()
    {
        var adapter = await PlacementAdapter.LoadAsync(Data);
        var a = new PlacementUnit("board", 1, 0, "云迹");
        var b = new PlacementUnit("bench", 3, 0, "云迹", Elite: true);
        var field = new PlacementField("m10", "board", [a, b, new("board", 4, 0, null), new("bench", 2, 0, null)])
        {
            Summons = [new("board", 2, 0, "机动盾牌", null), new("bench", 1, 0, "机动盾牌", null)]
        };
        var input = new PlacementInput(field, 5, "mode_multi_normal", false, null, [], null, null, null, null,
            new Dictionary<string, string?>(), "balanced");
        Assert.Null(adapter.Compute(input with { Field = field with { MapId = "missing" } }));
        var plan = adapter.Compute(input)!;
        PlacementPreview Run(params PlacementEdit[] edits) => adapter.Preview(plan, edits);
        var swap = Run(new(a.Cell, b.Cell, null), new(b.Cell, a.Cell, "up"));
        Assert.Null(swap.Error);
        Assert.NotNull(swap.Outcome);
        Assert.DoesNotContain(swap.Assumptions, s => s.Contains("朝向"));
        foreach (var to in new FieldCell[] { b.Cell, new("board", 0, 0), new("board", 2, 0), new("board", 4, 0),
                     new("board", 7, 0), new("bench", 2, 0), new("bench", 1, 0), new("bench", 11, 0), new("bench", 4, 1) })
            Failed(Run(new PlacementEdit(a.Cell, to, null)));
        var free = new FieldCell("board", 3, 0);
        Failed(Run(new PlacementEdit(b.Cell, free, "right")));
        Failed(Run(new PlacementEdit(field.Units[2].Cell, free, "right")));
        Failed(Run(new PlacementEdit(a.Cell, free, "0")));
        Failed(Run(new(a.Cell, free, null), new(a.Cell, a.Cell, "down")));
        Failed(Run(new(a.Cell, free, null), new(b.Cell, free, "up")));
    }

    [Fact]
    public async Task BossUsesItsOwnTerrainAndPreparedCombatInputs()
    {
        var adapter = await PlacementAdapter.LoadAsync(Data);
        var unit = new PlacementUnit("board", 2, 0, "银灰", "sure", true, [new("坚守盾牌", false)]);
        var input = new PlacementInput(new("m05", "boss", [unit]), 14, "mode_multi_abyss", false, "enemy_9013_acstmk",
            [], null, [new("egir", null)], null, null, new Dictionary<string, string?> { ["银灰"] = "skchr_svrash_3" }, "leak")
        {
            Modules = new Dictionary<string, string?> { ["银灰"] = "uniequip_002_svrash" },
            LayerTargets = ["阿戈尔"]
        };
        var plan = adapter.Compute(input)!;
        var extra = new FieldCell("board", 5, 0);
        Assert.Equal(BoardCellType.Blocked, adapter.FindMap("m05")!.At(new(5, 0)));
        var preview = adapter.Preview(plan, [new(unit.Cell, extra, null)]);
        Assert.Null(preview.Error);
        Assert.Equal(plan.Current!.Streams.Select(s => s.Label), preview.Outcome!.Streams.Select(s => s.Label));
        Assert.Empty(preview.Outcome.Layers);
        Assert.Contains("没读到的盟约层数未计入加成", preview.Assumptions);
        Assert.Equal(Json(plan.Current), Json(adapter.Preview(plan, []).Outcome));
    }

    [Fact]
    public async Task ScreenshotPreviewIsReadOnlyAndOnlyLatestRequestWins()
    {
        File.WriteAllText(Path.Combine(_root.FullName, "match-source.json"), Json("screenshot"));
        var api = await HostApi.CreateAsync(Data, _root.FullName);
        int starts = 0, subscriptions = 0;
        api.EnableLive(() => starts++, pending => pending, _ => { subscriptions++; return null; });
        api.SetScreenshotStatus("ready");
        var tracker = (FieldTracker)typeof(HostApi).GetField("_fieldTracker", Private)!.GetValue(api)!;
        var field = new FieldState("m02", 8, "manual",
            [new("board", 0, 0, 6, "塔露拉", "manual"), new("board", 1, 0, 6, "塔露拉", "manual") { Elite = true },
             new("board", 2, 0, 5, "迷迭香", "manual"), new("board", 3, 0, 1, "野鬃", "manual"),
             new("board", 0, 1, 2, "折光", "manual"), new("board", 1, 1, 3, "拉普兰德", "manual"),
             new("board", 2, 1, 2, "云迹", "manual"), new("board", 3, 1, 1, "卡达", "manual")], []);
        typeof(FieldTracker).GetProperty("State")!.SetValue(tracker, field);
        var timer = Stopwatch.StartNew();
        typeof(HostApi).GetMethod("SchedulePlacementCore", Private)!.Invoke(api, [true]);
        await Work(api);
        var plan = api.Placement!;
        double search = timer.Elapsed.TotalMilliseconds;
        Assert.Contains("现在的朝向按最好的算", plan.Assumptions);
        var before = Json(new { api.Field, api.Placement, api.Match });
        int events = 0;
        api.Changed += (_, _) => events++;
        api.PlacementOverlayChanged += _ => events++;
        api.ReadCurrentField = () => throw new InvalidOperationException();
        Failed(await Preview(api, plan with { BasedOn = "stale" }));
        Failed(await Preview(api, plan with { ComputedAt = "stale" }));
        Failed(Assert.IsType<PlacementPreview>(await api.InvokeAsync("previewPlacement", [])));
        var current = await Preview(api, plan);
        Assert.Equal(Json(plan.Current), Json(current.Outcome));
        Assert.DoesNotContain(current.Assumptions, s => s.Contains("层数按 0"));
        Assert.DoesNotContain("scene", Json(plan));
        var malformed = new { plan.BasedOn, plan.ComputedAt, moves = new[] {
            new { from = new { zone = "board", row = 0 }, to = field.Units[0].Cell, facing = "up" } } };
        Failed(Assert.IsType<PlacementPreview>(await api.InvokeAsync("previewPlacement",
            [JsonSerializer.SerializeToElement(malformed, HostApi.JsonOptions)])));
        var exact = await Preview(api, plan, plan.Moves.Select(m => new PlacementEdit(m.From, m.To, m.Facing)).ToArray());
        Assert.Equal(Json(plan.Recommended), Json(exact.Outcome));
        var a = field.Units[0].Cell;
        var b = field.Units[1].Cell;
        PlacementEdit[] swap = [new(a, b, "down"), new(b, a, null)];
        timer.Restart();
        var result = await Preview(api, plan, swap);
        double elapsed = timer.Elapsed.TotalMilliseconds;
        output.WriteLine($"8 人推荐 {search:F1} ms，互换推演 {elapsed:F1} ms");
        Assert.Null(result.Error);
        Assert.True(elapsed < search);
        Task<PlacementPreview> older, newer;
        lock (Gate(api))
        {
            older = Preview(api, plan);
            newer = Preview(api, plan, swap);
        }
        Failed(await older);
        Assert.Equal(Json(result.Outcome), Json((await newer).Outcome));
        Assert.Equal(0, events);
        Assert.Same(plan, api.Placement);
        Assert.Same(field, api.Field);
        Assert.Equal(before, Json(new { api.Field, api.Placement, api.Match }));
        api.SetScreenshotStatus("disconnected");
        Failed(await Preview(api, plan));
        api.SetScreenshotStatus("ready");
        typeof(FieldTracker).GetProperty("State")!.SetValue(tracker, field with { UpdatedAt = "new" });
        Failed(await Preview(api, plan));
        Assert.Equal((1, 0), (starts, subscriptions));
        await api.StopLiveAsync();
    }
}
