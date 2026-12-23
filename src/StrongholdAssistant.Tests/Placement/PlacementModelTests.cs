using ASPAssistant.Core.Placement;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public class PlacementModelTests
{
    private static string Data => Path.Combine(AppContext.BaseDirectory, "data");

    [Fact]
    public void MissingOrModifiedModelIsNotLoaded()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            Assert.Null(PlacementModel.Load(folder.FullName));
            var file = Path.Combine(folder.FullName, "placement-v0.2.0.genrs");
            using (var stream = File.Create(file)) stream.SetLength(9562883);
            Assert.Null(PlacementModel.Load(folder.FullName));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task CompareOnlyAtEqualStrengthAndNeverTradeLeaksForScore()
    {
        var map = (await GarrisonBoardStore.LoadAsync(Data))!.Find("m10")!;
        PlacementPlan Plan(double score, int leaks, double factor = 1) => new()
        {
            Map = map, Placed = [new("乌啾", new(0, 0), Facing.Right, PlacementRole.Damage, false, [], "乌啾")],
            Checks = [], Bench = [], ActiveCovenants = [], Objective = score, StreamFactor = factor,
            StreamResults = [new("飞行", "FLY", .01, new(5, 5 - leaks, leaks, 0, new Dictionary<string, int>(),
                new Dictionary<string, double>(), [], new Dictionary<int, int>()))]
        };
        var original = Plan(5, 1);
        Assert.True(PlacementPlanner.PreferProposal(original, Plan(6, 1)));
        Assert.False(PlacementPlanner.PreferProposal(original, Plan(5, 1)));
        Assert.False(PlacementPlanner.PreferProposal(original, Plan(6, 2)));
        Assert.False(PlacementPlanner.PreferProposal(original, Plan(6, 0, .8)));
    }

    [Fact]
    public async Task CandidateUsesOnlyMatchedVersionAndFailurePreservesMoves()
    {
        var adapter = await PlacementAdapter.LoadAsync(Data);
        var field = new PlacementField("m10", "test", [new("board", 0, 0, "乌啾", "sure", true, [])]);
        var input = new PlacementInput(field, 1, "mode_single_20", true, "enemy_9013_acstmk", ["FLY"],
            null, [], null, null, new Dictionary<string, string?>(), "balanced")
            { GameDataVersion = "act3autochess@V3_1_1", Hp = 21, Level = 3 };
        int calls = 0;
        string? Invalid(string request)
        {
            calls++;
            using var doc = System.Text.Json.JsonDocument.Parse(request);
            var state = doc.RootElement.GetProperty("state");
            Assert.Equal(21, state.GetProperty("lp").GetInt32());
            Assert.Equal(3, state.GetProperty("lvl").GetInt32());
            Assert.False(state.TryGetProperty("cap", out _));
            return "{";
        }
        var before = adapter.Compute(input)!;
        var rejected = adapter.Compute(input, predict: Invalid)!;
        Assert.Equal(1, calls);
        Assert.Equal(before.Moves, rejected.Moves);
        Assert.Equal(before.Score, rejected.Score);
        Assert.Contains(rejected.Assumptions, a => a.Contains("规程 20 下半"));
        adapter.Compute(input with { GameDataVersion = "act3autochess@V3_1" }, predict: Invalid);
        adapter.Compute(input with { Solo = false, Mode = "mode_multi_normal" }, predict: Invalid);
        Assert.Equal(1, calls);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => adapter.Compute(input, stop.Token, Invalid));
        Assert.Equal(1, calls);
    }
}
