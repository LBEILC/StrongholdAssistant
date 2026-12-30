using ASPAssistant.Core.Models;
using ASPAssistant.Core.Services;
using ASPAssistant.Tests.Services;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

[Collection("Native OCR")]
public sealed class AdaptAdviceTests(EnemyRecognitionFixture fixture)
{
    [Theory]
    [InlineData("adapt457-game2-r3.jpg", 3, "悬赏·特异I|悬赏·损伤III|悬赏·特异III", "enemyeffect_18_3|enemyeffect_18_6|enemyeffect_18_7")]
    [InlineData("adapt457-game2-r9.jpg", 9, "碎骨·悬赏|“墓碑”·悬赏|大鲍勃·悬赏", "enemyeffect_b_1|enemyeffect_b_17|enemyeffect_b_13")]
    [InlineData("adapt457-game2-r11.jpg", 11, "悬赏·持续I|悬赏·频次II|悬赏·特异III", "enemyeffect_13_7|enemyeffect_11_8|enemyeffect_16_2")]
    public async Task GameTwoBountyPhotosRetainNamedSlots(string image, int round, string names, string ids)
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var api = await HostApi.CreateAsync(data, directory.FullName);
            var reader = new AdaptReader(fixture.Engine, api.Catalog, []);
            var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", image));
            var page = Assert.IsType<AdaptReading>(await reader.ReadAsync(bytes, 1920, 1080, solo: true));
            var state = api.GetMatchState() with { ModeId = MatchFact<string?>.Of("mode_single_9") };
            var advice = api.BuildAdaptAdvice(state, page, round);
            Assert.Equal("bounty", advice.Family);
            Assert.Equal("ok", advice.Status);
            Assert.Null(advice.Reason);
            Assert.Equal(names.Split('|'), advice.Cards.Select(c => c.Name));
            Assert.Equal(ids.Split('|'), advice.Cards.Select(c => c.Id));
            Assert.Equal(new int?[] { 1, 2, 3 }, advice.Cards.Select(c => c.Rank).Order());
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task SoloRoundThreePhotoRanksBountiesInTheirOriginalSlots()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var api = await HostApi.CreateAsync(data, directory.FullName);
            var reader = new AdaptReader(fixture.Engine, api.Catalog, []);
            var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "TestData", "adapt457-r3.jpg"));
            var page = Assert.IsType<AdaptReading>(await reader.ReadAsync(bytes, 1920, 1080, solo: true));
            var state = api.GetMatchState() with { ModeId = MatchFact<string?>.Of("mode_single_9") };
            var advice = api.BuildAdaptAdvice(state, page, 3);
            Assert.Equal("bounty", advice.Family);
            Assert.Equal("ok", advice.Status);
            Assert.Null(advice.Reason);
            Assert.Equal(new[] { "悬赏·特异II", "悬赏·飞行II", "悬赏·损伤I" }, advice.Cards.Select(c => c.Name));
            Assert.Equal(new[] { "enemyeffect_20_7", "enemyeffect_13_9", "enemyeffect_12_4" }, advice.Cards.Select(c => c.Id));
            Assert.Equal(new[] { 0, 1, 2 }, advice.Cards.Select(c => c.Index));
            Assert.Equal(new int?[] { 1, 2, 3 }, advice.Cards.Select(c => c.Rank).Order());
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("mode_single_14", "规程等级14", 3)]
    [InlineData("mode_multi_hard", "绝境模拟", 6)]
    public async Task AdvicePreservesSlotsAndExpiresOnNextConfirmedRoundOrNewGame(string mode, string basis, int slots)
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var api = await HostApi.CreateAsync(Path.Combine(AppContext.BaseDirectory, "data"), directory);
            var state = api.GetMatchState() with { ModeId = MatchFact<string?>.Of(mode) };
            AdaptChoice card = new("chess_item_5_05_e_a", "天马之盔", "生命上限+60%", 5);
            var cards = new AdaptChoice?[slots];
            cards[0] = cards[2] = card;
            var advice = api.BuildAdaptAdvice(state, new("shop", cards), 9);
            Assert.Equal(basis, advice.Basis);
            Assert.Equal(Enumerable.Range(0, slots), advice.Cards.Select(c => c.Index));
            Assert.Null(advice.Cards[1].Rank);
            Assert.Equal(card.Id, advice.Cards[2].Id);
            Assert.Equal("ok", advice.Status);
            Assert.Equal(1, advice.Cards[0].Rank);
            Assert.Equal(2, advice.Cards[2].Rank);
            Assert.NotNull(advice.Cards[0].ClearRate);
            Assert.NotNull(advice.Cards[0].ReachedRound);
            var pushed = new List<AdaptAdvice?>();
            api.Changed += (name, value) => { if (name == "match") pushed.Add(((MatchInfo)value).AdaptAdvice); };
            api.PublishAdaptAdvice(advice);
            Assert.Equal(advice, Assert.Single(pushed));
            void Rest(int round) => api.ObserveEconomy(new(round, 8, 3, null, true));
            Rest(9); Rest(9);
            Assert.Equal(advice, api.Match.AdaptAdvice);
            Rest(10); Rest(10);
            Assert.Null(api.Match.AdaptAdvice);
            api.PublishAdaptAdvice(advice);
            await api.ResetMatchAsync();
            Assert.Null(api.Match.AdaptAdvice);
        }
        finally { Directory.Delete(directory, true); }
    }
}
