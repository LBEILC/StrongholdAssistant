using System.Reflection;
using System.Text.Json;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Placement;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public sealed class LiveFieldTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private Task<HostApi> Create() => HostApi.CreateAsync(Path.Combine(AppContext.BaseDirectory, "data"), _root.FullName);
    public void Dispose() => _root.Delete(true);

    private static readonly ReplayBoardUnit Cloud = new()
    {
        Zone = "board", Row = 0, Col = 2, Facing = "right", CharId = "char_4165_ctrail",
        ChessId = "chess_char_2_11_a", Tier = 2, Elite = false, Equipment = []
    };
    private static readonly ReplayFrame Ready = new("ready", 1, 1, 5, "V3_1_1", "2026-12-01T00:00:00Z",
        new("mode_single_17", "规程等级17"), "m02", Board: [Cloud], Bench: new([], []));

    // 模拟 ApplyFrame 赋值完 Match 的接线点，不需要任何真实来源。
    private static void Apply(HostApi api, ReplayFrame? frame, bool newMatch = false)
    {
        typeof(HostApi).GetProperty(nameof(HostApi.Match))!.SetValue(api, api.Match with
        {
            Replay = frame, Mode = frame?.Mode, Solo = frame?.Mode?.Id.StartsWith("mode_single_") == true
        });
        typeof(HostApi).GetMethod("ApplyLiveField", Private)!.Invoke(api, [frame, newMatch]);
    }

    private static Task Work(HostApi api) => (Task)typeof(HostApi).GetField("_placementWork", Private)!.GetValue(api)!;

    [Fact]
    public async Task HoldsOnlyConfirmedNamesIncludingOverflowAndKeepsUnknownCells()
    {
        var api = await Create();
        int reads = 0, fields = 0, boards = 0;
        api.ReadCurrentField = () => { reads++; throw new InvalidOperationException(); };
        api.EnableLive(() => reads++, pending => pending, _ => null);
        api.Changed += (kind, _) => { if (kind == "field") fields++; if (kind == "board") boards++; };
        var bench = new ReplayBenchUnit
        {
            Zone = "bench", Row = 0, Col = 10, CharId = Cloud.CharId, ChessId = Cloud.ChessId,
            Tier = 2, Elite = false, Equipment = []
        };
        var frame = Ready with
        {
            Board = [Cloud with
            {
                ChessId = "chess_char_2_11_b", Elite = true,
                Equipment = [new() { ChessId = "chess_item_3_14_e_b", Elite = true },
                    new() { ChessId = "chess_item_6_03_e_a", Elite = false }]
            }, Cloud with { Col = 3, CharId = null, Tier = null }],
            Bench = new([bench, bench with { Col = null, CharId = "char_135_halo", ChessId = "chess_char_2_22_a" }],
                [new() { Col = 0, ChessId = "chess_item_1_01_e_a", Elite = false },
                 new() { Col = null, ChessId = "chess_item_4_08_e_a", Elite = false }]),
            Shop = new ReplayStockedShop { State = "open", Money = 0, Level = 2, UpgradeCost = 5,
                Offers = [new ReplayOperatorOffer { Kind = "char", ChessId = "chess_char_1_16_a",
                    CharId = "char_194_leto", Slot = 0, Price = 1, Locked = false, Tier = 1, Elite = false }] }
        };
        Apply(api, frame);
        var field = Assert.IsType<FieldState>(await api.InvokeAsync("field", []));
        Assert.Equal(("m02", 5, frame.At), (field.MapId, field.Round, field.UpdatedAt));
        Assert.Equal(["云迹", "星源"], field.Roster.Select(r => r.Operator));
        Assert.Empty(HostApi.TrackingGroupMembers([new(1, [new("星源"), new("烈夏")])], field, []));
        Assert.Equal(new FieldBenchItem(0, "维式重锤"), Assert.Single(field.BenchItems!));
        Assert.Collection(field.Units,
            u => Assert.Equal(new FieldCell("bench", 10, 0), u.Cell),
            u =>
            {
                Assert.Equal(("云迹", "sure", true), (u.Operator, u.Status, u.Elite));
                Assert.Equal([new FieldEquipment("伊比利亚骨刺刀", true), new("变形同构体", false)], u.Equipment!);
            },
            u => Assert.True(u is { Operator: null, Status: "unknown", Source: null, Tier: 2, Col: 3 }));
        Assert.Empty(field.Log);
        Apply(api, frame with { At = "2026-12-01T00:01:00Z", Sequence = 2, Shop = null, Board = frame.Board!.Reverse().ToArray() });
        Assert.Same(field, api.Field);
        Assert.Equal((1, 1), (fields, boards));
        Assert.Null(api.Placement);
        Apply(api, frame with { Board = null, Bench = null });
        Assert.Null(api.Field);
        Assert.NotEmpty(api.Board()!.Routes);
        Apply(api, Ready with { Board = [] });
        Assert.Empty(api.Field!.Units);
        Assert.Empty(api.Field.Roster);
        Assert.Empty(api.Field.BenchItems!);
        Apply(api, null);
        Assert.Null(api.Field);
        Assert.Null(api.Board());
        Assert.Equal((4, 2, 0), (fields, boards, reads));
        await api.StopLiveAsync();
    }

    [Fact]
    public async Task UsesBossTerrainAndLeavesUnknownRoutesAndSideUnset()
    {
        var api = await Create();
        api.EnableLive(() => { }, pending => pending, _ => null);
        var frame = Ready with { Mode = new("mode_multi_abyss", "深渊"), Round = 13, MapId = "m05",
            Board = [Cloud with { Col = 5 }, Cloud with { Col = 1 }] };
        Apply(api, frame);
        Assert.Equal('X', api.Board()!.Cells![0][7]);
        Assert.Empty(api.Field!.Units);
        Assert.Equal("云迹", Assert.Single(api.Field.Roster).Operator);
        Apply(api, frame with { Round = 14 });
        var boss = Assert.IsType<BoardView>(await api.InvokeAsync("board", []));
        Assert.True(boss.BossRound);
        Assert.Equal('G', boss.Cells![0][7]);
        Assert.Equal('H', boss.Cells[0][3]);
        Assert.Equal(5, Assert.Single(api.Field!.Units).Col);
        Assert.Empty(boss.Routes);
        Assert.Null(boss.Side);
        Apply(api, frame with { MapId = null, Mode = null, Board = [Cloud], Bench = null });
        Assert.Null(api.Board());
        Assert.Null(api.Field!.BenchItems);
        Assert.Single(api.Field.Units);
        Assert.Null(api.Placement);
        await api.StopLiveAsync();
    }

#if SA_PLACEMENT
    [Fact]
    public async Task InternalModelReranksPassiveFieldWithoutCapture()
    {
        Assert.NotNull(PlacementModel.Predictor);
        var api = await Create();
        int reads = 0;
        api.EnableLive(() => reads++, pending => pending, _ => null);
        api.SaveSettings(api.Settings with { PlacementGoal = "balanced" });
        var frame = Ready with
        {
            Mode = new("mode_single_20", "规程等级20"), Round = 8, MapId = "m01",
            Board = [
                Piece(0, 0, 5, 14, "char_1019_siege2"), Piece(2, 0, 4, 14, "char_1034_jesca2"),
                Piece(0, 1, 4, 15, "char_4072_ironmn"), Piece(1, 1, 1, 5, "char_185_frncat"),
                Piece(0, 2, 2, 7, "char_4031_liesel"), Piece(1, 2, 2, 10, "char_4114_harold"),
                Piece(0, 3, 2, 11, "char_4165_ctrail"), Piece(1, 3, 2, 22, "char_135_halo")]
        };
        typeof(HostApi).GetProperty(nameof(HostApi.Match))!.SetValue(api, api.Match with
        {
            BossId = "enemy_9013_acstmk", EnemyTypes = ["DOT", "ELEMENT", "FLY"],
            CovenantBar = [new("victoria", 1, 50, 8, frame.At!)]
        });
        Apply(api, frame, true);
        await Work(api);
        var result = Assert.IsType<PlacementResult>(api.Placement);
        Assert.Equal(8, result.Moves.Length);
        Assert.Equal(8, result.Moves.Select(m => m.To).Distinct().Count());
        Assert.Equal(0, reads);
        var input = (PlacementInput)typeof(HostApi).GetMethod("PlacementRequest", Private)!
            .Invoke(api, [api.Field, 8, api.Match, api.Settings])!;
        var baseline = (await PlacementAdapter.LoadAsync(Path.Combine(AppContext.BaseDirectory, "data"))).Compute(input)!;
        Assert.True(result.Score > baseline.Score, $"原分 {baseline.Score}，本次 {result.Score}");
        Assert.True(result.Recommended!.Leaked <= baseline.Recommended!.Leaked);
        Apply(api, null);
        Assert.Null(api.Placement);
        Assert.Equal(0, reads);

        static ReplayBoardUnit Piece(int col, int row, int tier, int order, string id) => Cloud with
        {
            Row = row, Col = col, Tier = tier, CharId = id, Elite = row == 0,
            ChessId = $"chess_char_{tier}_{order:00}_{(row == 0 ? 'b' : 'a')}"
        };
    }
#endif

    [Fact]
    public async Task ReusesPlacementWithoutScreenshotEconomyAndDiscardsPriorMatchAndSource()
    {
        var api = await Create();
#if DEBUG
        api.EnableLiveCheck(_ => null);
#else
        api.EnableLive(() => { }, pending => pending, _ => null);
#endif
        api.SaveSettings(api.Settings with { PlacementGoal = "leak" });
        int overlays = 0;
        api.PlacementOverlayChanged += plan => { if (plan != null) overlays++; };
        Assert.False(api.Settings.FieldAuto);
        Assert.Null(api.Match.Economy);
        Apply(api, Ready);
        var job = Work(api);
        Apply(api, Ready with { Sequence = 2, At = "2026-12-01T00:00:01Z" });
        Assert.Same(job, Work(api));
        await job;
        var first = Assert.IsType<PlacementResult>(await api.InvokeAsync("placement", []));
        Assert.Equal((Ready.At, "leak"), (first.BasedOn, first.Goal));
        Assert.Equal("云迹", Assert.Single(first.Moves).Operator);
        Assert.Equal(0, overlays);
        await Assert.ThrowsAsync<ArgumentException>(() => api.InvokeAsync("runPlacement", []));
        var generation = typeof(HostApi).GetField("_placementGeneration", Private)!.GetValue(api);
        Apply(api, Ready with { MatchId = 2 }, newMatch: true);
        Assert.Null(api.Placement);
        var next = Work(api);
        Assert.NotSame(job, next);
        typeof(HostApi).GetMethod("PublishPlacement", Private)!.Invoke(api, [first, generation, null]);
        Assert.Null(api.Placement);
        await api.InvokeAsync("selectMatchSource", [JsonSerializer.SerializeToElement("screenshot")]);
        Apply(api, null, newMatch: true);
        await next;
        Assert.Null(api.Field);
        Assert.Null(api.Placement);
        await api.InvokeAsync("selectMatchSource", [JsonSerializer.SerializeToElement("passive")]);
        Assert.Null(api.Field);
        Assert.Null(api.Board());
        await api.StopLiveAsync();
    }

    [Fact]
    public async Task PreviewKeepsOnlyTheReplayTableAndBoard()
    {
        var api = await Create();
        api.EnablePreview(send => send(Ready), _ => { });
        Apply(api, Ready);
        Assert.NotNull(api.Match.ReplayTable);
        Assert.NotNull(api.Board());
        Assert.Null(api.Field);
        Assert.Null(api.Placement);
    }
}
