using System.Text.Json;
using System.Text.Json.Nodes;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public sealed class ReplayInventoryTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private string FilePath => Path.Combine(_root.FullName, "preview.json");
    private Task<HostApi> Create(string? path = null) =>
        HostApi.CreateAsync(Path.Combine(AppContext.BaseDirectory, "data"), _root.FullName, path);
    public void Dispose() => _root.Delete(true);

    private static Task<object?> Select(HostApi api, string mode) =>
        api.InvokeAsync("selectMatchSource", [JsonSerializer.SerializeToElement(mode)]);

    private static JsonObject Message(HostApi api) =>
        JsonSerializer.SerializeToNode(api.Match, HostApi.JsonOptions)!.AsObject();

    private static JsonObject Confirmed(object value) => JsonSerializer.SerializeToNode(new
        { source = "passive", valid = true, confirmation = "server", value })!.AsObject();

    private static JsonObject Snapshot()
    {
        var item = new { chessId = "chess_item_1_01_e_a", elite = false };
        var op = new { chessId = "chess_char_1_18_b", elite = true, charId = (string?)null, tier = (int?)null };
        var board = new { op.chessId, op.elite, op.charId, op.tier, equipment = new[] { item },
            zone = "board", col = 6, row = 3, facing = (string?)null };
        var unit = new { op.chessId, op.elite, op.charId, op.tier, equipment = Array.Empty<object>(),
            zone = "bench", col = 10, row = 0 };
        var bench = new { units = new[] { unit }, items = new[] { new { item.chessId, item.elite, col = 6 } } };
        var shop = new { state = "open", money = 0, level = 6, upgradeCost = (int?)null, offers = new object[]
        {
            new { slot = 1, price = 2, locked = true, kind = "char", op.chessId, op.elite, op.charId, op.tier },
            new { slot = 5, price = 1, locked = false, kind = "item", item.chessId, item.elite }
        } };
        return JsonSerializer.SerializeToNode(new { matchId = 1, mode = "passive", status = "ready", round = 2,
            gameVersion = "V3_1_1", sequence = 3, eventTime = 1000,
            fields = new { board = Confirmed(new[] { board }), bench = Confirmed(bench), shop = Confirmed(shop) } })!.AsObject();
    }

    [Fact]
    public async Task ExposesOnlyReadOnlyValuesAndClearsOnSwitchFailureAndNewMatch()
    {
        File.WriteAllText(FilePath, Snapshot().ToJsonString());
        var api = await Create(FilePath);
        var frame = Assert.IsType<ReplayFrame>(api.Match.Replay);
        var board = Assert.Single(frame.Board!);
        Assert.Null(board.CharId);
        Assert.Null(board.Tier);
        Assert.Null(board.Facing);
        Assert.True(board.Elite);
        Assert.Equal("chess_item_1_01_e_a", Assert.Single(board.Equipment).ChessId);
        Assert.Equal(10, Assert.Single(frame.Bench!.Units).Col);
        Assert.Equal(6, Assert.Single(frame.Bench.Items).Col);
        var shop = Assert.IsType<ReplayStockedShop>(frame.Shop);
        Assert.Equal(0, shop.Money);
        Assert.Null(shop.UpgradeCost);
        Assert.True(Assert.IsType<ReplayOperatorOffer>(shop.Offers[0]).Locked);
        Assert.Equal(5, Assert.IsType<ReplayItemOffer>(shop.Offers[1]).Slot);
        Assert.Null(api.Match.Economy);
        Assert.Null(api.Field);
        Assert.Null(api.Match.StrategyAdvice);
        Assert.Null(api.GetMatchState().Money.Value);
        Assert.Null(api.GetMatchState().Units.Value);
        Assert.Empty(api.History());
        var message = Message(api);
        Assert.False(message.ContainsKey("replay"));
        var source = Snapshot()["fields"]!;
        var expected = new JsonObject { ["matchId"] = 1, ["sequence"] = 3, ["round"] = 2 };
        foreach (var key in new[] { "board", "bench", "shop" })
            expected[key] = source[key]!["value"]!.DeepClone();
        Assert.True(JsonNode.DeepEquals(expected, message["replayTable"]));

        await Select(api, "screenshot");
        Assert.Null(api.Match.Replay);
        Assert.False(Message(api).ContainsKey("replayTable"));
        await Select(api, "passive");
        Assert.NotNull(api.Match.Replay!.Bench);
        await Select(api, "screenshot");
        File.WriteAllText(FilePath, "{}");
        Assert.Equal(new MatchSourceState("passive", "invalid"), await Select(api, "passive"));
        Assert.Null(api.Match.Replay);
        Assert.False(Message(api).ContainsKey("replayTable"));
        await Select(api, "screenshot");
        var next = Snapshot();
        next["matchId"] = 2;
        next["fields"] = new JsonObject();
        File.WriteAllText(FilePath, next.ToJsonString());
        Assert.Equal(new MatchSourceState("passive", "ready"), await Select(api, "passive"));
        Assert.Null(api.Match.Replay!.Board);
        Assert.Null(api.Match.Replay.Bench);
        Assert.Null(api.Match.Replay.Shop);
        Assert.True(JsonNode.DeepEquals(Message(api)["replayTable"], JsonNode.Parse("""
            {"matchId":2,"sequence":3,"round":2,"board":null,"bench":null,"shop":null}
            """)));
    }

    [Fact]
    public async Task NextReadingReplacesAllThreeFieldsAndOldCallbacksCannotRestoreThem()
    {
        var api = await Create();
        Assert.False(Message(api).ContainsKey("replayTable"));
        File.WriteAllText(FilePath, Snapshot().ToJsonString());
        var full = api.ReadReplay(FilePath);
        var sends = new List<Action<ReplayFrame>>();
        api.EnablePreview(sends.Add, apply => apply(full));
        Assert.False(Message(api).ContainsKey("replayTable"));
        var first = Assert.Single(sends);
        first(full);
        Assert.NotNull(api.Match.Replay!.Board);
        first(new("ready", 1, 4, 2));
        Assert.Null(api.Match.Replay!.Board);
        Assert.Null(api.Match.Replay.Bench);
        Assert.Null(api.Match.Replay.Shop);
        first(full with { Sequence = 5 });
        Assert.NotNull(api.Match.Replay.Shop);
        first(new("disconnected", 1));
        first(full with { Sequence = 6 });
        Assert.Null(api.Match.Replay);
        Assert.False(Message(api).ContainsKey("replayTable"));
        await Select(api, "screenshot");
        Assert.NotNull(api.Match.Replay);
        Assert.False(Message(api).ContainsKey("replayTable"));
        await Select(api, "passive");
        first(full with { MatchId = 5 });
        Assert.Null(api.Match.Replay);
        sends[1](full);
        sends[1](new("ready", 2, 1, 1));
        sends[1](full with { Sequence = 7 });
        Assert.Null(api.Match.Replay!.Board);
        Assert.Null(api.Match.Replay.Bench);
        Assert.Null(api.Match.Replay.Shop);
        await api.ResetMatchAsync();
        Assert.False(Message(api).ContainsKey("replayTable"));
    }

    [Fact]
    public async Task PreservesUnknownColumnsEmptyCollectionsClosedShopAndChoice()
    {
        var api = await Create();
        var input = Snapshot();
        var fields = input["fields"]!;
        ReplayFrame Read()
        {
            File.WriteAllText(FilePath, input.ToJsonString());
            var next = api.ReadReplay(FilePath);
            Assert.Equal("ready", next.Status);
            return next;
        }
        fields["board"] = Confirmed(Array.Empty<object>());
        var bench = fields["bench"]!["value"]!;
        foreach (var key in new[] { "units", "items" })
        {
            var row = bench[key]!.AsArray();
            row[0]!["col"] = null;
            row.Add(row[0]!.DeepClone());
        }
        var shop = fields["shop"]!["value"]!;
        var offers = shop["offers"]!.AsArray();
        offers.Add(offers[1]!.DeepClone());
        shop["state"] = "choice";
        for (int i = 0; i < offers.Count; i++)
        {
            offers[i]!["slot"] = i;
            offers[i]!["price"] = 0;
        }
        var choice = Read();
        Assert.Empty(choice.Board!);
        Assert.All(choice.Bench!.Units, u => Assert.Null(u.Col));
        Assert.All(choice.Bench.Items, i => Assert.Null(i.Col));
        Assert.Equal("choice", choice.Shop!.State);
        fields["board"] = JsonNode.Parse("""{"source":"unknown","valid":false,"confirmation":"unknown","value":null}""");
        fields["bench"] = Confirmed(new { units = Array.Empty<object>(), items = Array.Empty<object>() });
        offers.Clear();
        shop["state"] = "open";
        var empty = Read();
        Assert.Null(empty.Board);
        Assert.Empty(empty.Bench!.Units);
        Assert.Empty(empty.Bench.Items);
        Assert.Empty(Assert.IsType<ReplayStockedShop>(empty.Shop).Offers);
        fields["shop"] = Confirmed(new { state = "closed" });
        Assert.IsType<ReplayClosedShop>(Read().Shop);
        fields["shop"] = fields["board"]!.DeepClone();
        Assert.Null(Read().Shop);
    }

    [Fact]
    public async Task RejectsInvalidEvidenceUnexpectedMembersAndMalformedPieces()
    {
        var api = await Create();
        var sample = Snapshot().ToJsonString();
        void Reject(string from, string to)
        {
            string changed = sample.Replace(from, to);
            Assert.NotEqual(sample, changed);
            File.WriteAllText(FilePath, changed);
            Assert.Equal("invalid", api.ReadReplay(FilePath).Status);
        }
        Reject("\"round\":2", "\"round\":null");
        Reject("\"passive\",\"valid\"", "\"screenshot\",\"valid\"");
        Reject("\"server\"", "\"reported\"");
        Reject("\"valid\":true", "\"valid\":false");
        Reject("\"board\":{", "\"other\":{");
        Reject("\"board\":{", "\"\\ud800\":{");
        Reject("\"chessId\":", "\"entity\":1,\"chessId\":");
        Reject("\"col\":6", "\"col\":5,\"col\":6");
        Reject("\"col\":6", "\"col\":7");
        Reject("\"row\":3", "\"row\":4");
        Reject("\"zone\":\"board\"", "\"zone\":\"bench\"");
        Reject("\"facing\":null", "\"facing\":\"north\"");
        Reject("\"col\":10", "\"col\":0");
        Reject("\"tier\":null", "\"tier\":7");
        Reject("\"charId\":null", "\"charId\":\"someone\"");
        Reject("\"elite\":true,", "");
        Reject("\"equipment\":[]", "\"equipment\":[null]");
        Reject("\"items\":[{", "\"items\":[{\"tier\":1,");
        Reject("\"slot\":5", "\"charId\":null,\"slot\":5");
        Reject("\"money\":0", "\"money\":-1");
        Reject("\"level\":6", "\"level\":7");
        Reject("\"upgradeCost\":null", "\"upgradeCost\":1");
        Reject("\"open\"", "\"closed\"");
        Reject("\"open\"", "\"choice\"");
        Reject("\"kind\":\"char\"", "\"kind\":\"item\"");
        Reject("\"slot\":5", "\"slot\":6");
        Reject("\"slot\":5", "\"slot\":1");
        Reject("\"price\":2", "\"price\":-1");
        Reject("\"locked\":false", "\"locked\":0");

        foreach (var key in new[] { "board", "bench", "shop" })
        {
            var input = Snapshot();
            var fields = input["fields"]!;
            foreach (var bad in new[] { "null",
                """{"source":"passive","valid":true,"confirmation":"server","value":null}""",
                """{"source":"unknown","valid":false,"confirmation":"unknown","value":[]}""" })
            {
                fields[key] = JsonNode.Parse(bad);
                File.WriteAllText(FilePath, input.ToJsonString());
                Assert.Equal("invalid", api.ReadReplay(FilePath).Status);
            }
        }
        foreach (var key in new[] { "board", "units", "items" })
        {
            var input = Snapshot();
            var fields = input["fields"]!;
            var row = (key == "board" ? fields[key]!["value"] : fields["bench"]!["value"]![key])!.AsArray();
            row.Add(row[0]!.DeepClone());
            File.WriteAllText(FilePath, input.ToJsonString());
            Assert.Equal("invalid", api.ReadReplay(FilePath).Status);
        }
    }
}
