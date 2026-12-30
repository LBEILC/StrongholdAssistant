using System.Text.Json;
using ASPAssistant.Core.Placement;

namespace StrongholdAssistant.Tests;

public class AlphaPlacementTests
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "data");

    private static async Task<(PlacementInput Input, GarrisonMap Map, PlacementCandidate[] Pool, PlacementOptions Options)> Board()
    {
        var map = (await GarrisonBoardStore.LoadAsync(Data))!.Find("m10")!;
        PlacementUnit[] units =
        [
            new("board", 2, 1, "折桠", "sure", true, [new("炎国短刀", true)]),
            new("bench", 1, 0, "折桠", "sure", false),
            new("board", 0, 0, "截云", "sure", false),
            new("board", 1, 0, "折桠", "sure", false)
        ];
        var input = new PlacementInput(new("m10", "now", units)
        {
            Summons = [new("board", 3, 0, "幻影", "夜莺")]
        }, 10, "mode_single_20", true, "enemy_9013_acstmk", [], null, [new("yan", 17)], null, null,
            new Dictionary<string, string?>(), "balanced");
        var melee = new OperatorProfile { Position = "近战" };
        PlacementCandidate[] pool =
        [
            new("折桠", true, 2) { Profile = melee }, new("折桠", false) { Profile = melee },
            new("折桠", false, 1) { Profile = melee }, new("截云", false) { Profile = new() { Position = "远程" } }
        ];
        var options = new PlacementOptions
        {
            Round = 10, FieldCount = 3,
            Start = new Dictionary<string, (BoardCell, Facing)>
            {
                ["折桠#3"] = (new(2, 1), Facing.Down), ["截云"] = (new(0, 0), Facing.Up),
                ["折桠#2"] = (new(1, 0), Facing.Right)
            },
            Pins = new Dictionary<string, PlacementPin> { ["截云"] = new(new(0, 0), Facing.Up) },
            FieldPins = new HashSet<string> { "折桠#2" }, BenchPins = new HashSet<string> { "折桠" },
            OccupiedCells = new HashSet<BoardCell> { new(4, 0) },
            Routes = EnemyRouteStore.Load(Data).Find("m10", 10, input.Mode, input.BossId)
        };
        return (input, map, pool, options);
    }

    private const string Valid = """{"mode":"b","src":"greedy","illegal":0,"fallback":null,"plan":[[3,"12,5","LEFT"],[1,"12,3","UP"],[2,"11,4","DOWN"]]}""";

    [Fact]
    public async Task MapsCurrentCopiesByUidAndPreservesOriginals()
    {
        var (input, map, pool, options) = await Board();
        string Snapshot() => JsonSerializer.Serialize(new { input, pool, options, map.CellRows },
            new JsonSerializerOptions { IncludeFields = true });
        var before = Snapshot();
        var result = AlphaPlacement.Suggest(input, map, pool, options, request =>
        {
            using var doc = JsonDocument.Parse(request);
            var root = doc.RootElement;
            Assert.Equal("b", root.GetProperty("mode").GetString());
            var state = root.GetProperty("state");
            Assert.Equal("act3autochess_m10", state.GetProperty("stage").GetString());
            Assert.Equal("boss_1", state.GetProperty("bossId").GetString());
            var pieces = state.GetProperty("pieces");
            Assert.Equal(3, pieces.GetArrayLength());
            Assert.Equal("chess_char_2_24_a", pieces[0].GetProperty("id").GetString());
            Assert.Equal("chess", pieces[0].GetProperty("kind").GetString());
            Assert.Equal("chess_char_1_01_a", pieces[1].GetProperty("id").GetString());
            Assert.Equal("chess_char_1_01_b", pieces[2].GetProperty("id").GetString());
            Assert.Equal(3, pieces[2].GetProperty("uid").GetInt32());
            Assert.Equal("11,5", pieces[2].GetProperty("at").GetString());
            Assert.Equal("DOWN", pieces[2].GetProperty("d").GetString());
            Assert.Equal("chess_item_3_03_e_b", pieces[2].GetProperty("it")[0].GetString());
            var cells = state.GetProperty("deployMap").EnumerateArray().ToDictionary(v => v[0].GetString()!, v => v[1].GetString());
            Assert.Equal("ranged", cells["12,3"]);
            Assert.Equal("melee", cells["11,4"]);
            Assert.DoesNotContain("12,6", cells.Keys);
            Assert.DoesNotContain("12,7", cells.Keys);
            Assert.DoesNotContain("9,6", cells.Keys);
            Assert.Equal(1, state.GetProperty("bonds").GetProperty("ursusShip")[0].GetInt32());
            Assert.Equal(17, state.GetProperty("bonds").GetProperty("yanShip")[2].GetInt32());
            Assert.Equal("[9,10]", state.GetProperty("wave").GetProperty("routes")[0].GetProperty("s").GetRawText());
            return Valid;
        });
        Assert.NotNull(result);
        Assert.Equal(3, result.Count);
        Assert.Equal((new BoardCell(0, 0), Facing.Up), result["截云"]);
        Assert.Equal((new BoardCell(1, 1), Facing.Down), result["折桠#2"]);
        Assert.Equal((new BoardCell(2, 0), Facing.Left), result["折桠#3"]);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task HiddenCoreUsesBossTerrainAndKeepsFixedWolfInRange()
    {
        var (input, _, _, _) = await Board();
        var map = (await GarrisonBoardStore.LoadAsync(Data))!.Find("m05", true)!;
        var vigil = (await new JsonDataStore(Data).LoadOperatorsAsync()).Single(o => o.Name == "伺夜");
        input = input with
        {
            Round = 15,
            Field = new("m05", "now", [new("board", 5, 0, vigil.Name, "sure", false)])
            {
                Summons = [new("board", 4, 0, "狼群", vigil.Name)]
            }
        };
        PlacementCandidate[] pool = [new(vigil.Name, false) { Profile = vigil.Profile }];
        var options = new PlacementOptions
        {
            FieldCount = 1, Start = new Dictionary<string, (BoardCell, Facing)> { [vigil.Name] = (new(5, 0), Facing.Left) },
            Routes = EnemyRouteStore.Load(Data).Find("m05", 15, input.Mode, input.BossId)
        };
        const string response = """{"mode":"b","src":"greedy","illegal":0,"fallback":null,"plan":[[1,"12,8","LEFT"]]}""";
        var result = AlphaPlacement.Suggest(input, map, pool, options, json =>
        {
            using var doc = JsonDocument.Parse(json);
            var state = doc.RootElement.GetProperty("state");
            Assert.True(state.GetProperty("boss").GetBoolean());
            Assert.True(state.GetProperty("hidden").GetBoolean());
            Assert.Equal("boss_8", state.GetProperty("bossId").GetString());
            var route = state.GetProperty("wave").GetProperty("routes")[0];
            Assert.Equal("[2,10]", route.GetProperty("s").GetRawText());
            Assert.Equal("[1,3]", route.GetProperty("e").GetRawText());
            return response;
        });
        Assert.NotNull(result);
        Assert.Equal((new BoardCell(5, 0), Facing.Left), result[vigil.Name]);
        Assert.Null(AlphaPlacement.Suggest(input, map, pool, options, _ => response.Replace("LEFT", "RIGHT")));
    }

    [Fact]
    public async Task RejectsIncompleteOrIllegalReplyAsAWhole()
    {
        var (input, map, pool, options) = await Board();
        string?[] invalid =
        [
            null, "{", "{}", Valid.Replace("greedy", "start"), Valid.Replace("null", "\"unplaced\""),
            Valid.Replace("\"illegal\":0", "\"illegal\":1"), Valid.Replace("12,5", @"\uD800"),
            Valid.Replace("\"b\"", "\"a\""), Valid.Replace("[3,", "[2,"), Valid.Replace("[3,", "[4,"),
            Valid.Replace("[3,\"12,5\",\"LEFT\"],", ""), Valid.Replace("LEFT", "0"), Valid.Replace("UP", "DOWN"),
            Valid.Replace("12,5", "11,4"), Valid.Replace("12,5", "11,3"), Valid.Replace("12,5", "12,6"),
            Valid.Replace("12,5", "12,7"), Valid.Replace("12,5", "9,6"), Valid.Replace("12,5", "12,10"),
            Valid.Replace("12,5", "13,5"), Valid.Replace("12,5", "012,5")
        ];
        foreach (var response in invalid)
            Assert.Null(AlphaPlacement.Suggest(input, map, pool, options, _ => response));
    }

    [Fact]
    public async Task SkipsUncertainBoardOrConflictingLocksBeforePrediction()
    {
        var (input, map, pool, options) = await Board();
        string? Unexpected(string _) => throw new InvalidOperationException("不应调用模型");
        foreach (var bad in new[] { options with { Start = null }, options with { FieldCount = 2 },
            options with { FieldPins = new HashSet<string> { "折桠" } },
            options with { BenchPins = new HashSet<string> { "折桠#2" } } })
            Assert.Null(AlphaPlacement.Suggest(input, map, pool, bad, Unexpected));
        var first = input.Field.Units[0];
        foreach (var bad in new[] { first with { Elite = null }, first with { Status = "pending" },
            first with { Operator = null }, first with { Row = 2 } })
        {
            var field = input.Field with { Units = [bad, .. input.Field.Units.Skip(1)] };
            Assert.Null(AlphaPlacement.Suggest(input with { Field = field }, map, pool, options, Unexpected));
        }
        Assert.Null(AlphaPlacement.Suggest(input with { Mode = "unknown" }, map, pool, options, Unexpected));
        Assert.Null(AlphaPlacement.Suggest(input, map, pool[1..], options, Unexpected));
        // 自选 Pith 没有本局槽号，不能映到同名赠送棋子。
        var diy = new PlacementField("m10", "now", [new("board", 0, 0, "Pith", "sure", false)]);
        Assert.Null(AlphaPlacement.Suggest(input with { Field = diy }, map,
            [new("Pith", false) { Profile = new() { Position = "远程" } }],
            new PlacementOptions { Start = new Dictionary<string, (BoardCell, Facing)> { ["Pith"] = (new(0, 0), Facing.Right) } },
            Unexpected));
    }
}
