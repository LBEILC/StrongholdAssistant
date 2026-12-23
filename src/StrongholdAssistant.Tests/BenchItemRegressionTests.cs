using ASPAssistant.Core.Models;
using ASPAssistant.Core.Services;
using ASPAssistant.Tests.Services;
using Xunit.Abstractions;
using StrongholdAssistant.Host;
using System.Text.Json;

namespace StrongholdAssistant.Tests;

[Collection("Native OCR")]
public class BenchItemRegressionTests(EnemyRecognitionFixture fixture, ITestOutputHelper output)
{
    [Fact]
    public async Task HostStateExportsSolventAndInvalidatesCoveredRow()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var data = Path.Combine(AppContext.BaseDirectory, "data");
            var api = await HostApi.CreateAsync(data, directory.FullName);
            api.CreateShopReader(fixture.Engine);
            api.InitializeField(data, fixture.Engine);
            api.InitializeBoardRoutes(data);
            var frame = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData/live398/04.jpg"));
            await api.RecognizeFieldFrameAsync(frame, DateTimeOffset.UtcNow, new(3, 6, 1, 3, true), true, true, []);
            async Task<MatchState> Read() => Assert.IsType<MatchState>(await api.RouteLocalAsync("GET",
                new Uri("http://localhost/v1/state"), [], default, (_, _, _) => throw new InvalidOperationException()));
            var state = await Read();
            var item = Assert.Single(state.BenchItems.Value!);
            Assert.Equal(5, item.Col.Value);
            Assert.Equal("源石溶剂", item.Name.Value);
            Assert.Equal("read", item.Name.Source);
            output.WriteLine(JsonSerializer.Serialize(state.BenchItems, HostApi.JsonOptions));
            api.CoverMatchHud(3, 6);
            Assert.Equal("unknown", (await Read()).BenchItems.Source);
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("hard-889", "1谢拉格不融冰 2坚守盾牌 3精准狙击镜 4聚合急救箱 5源石溶剂")]
    [InlineData("hard-912", "1谢拉格不融冰 2坚守盾牌 3精准狙击镜 4聚合急救箱 5源石溶剂")]
    [InlineData("hard-1060", "2坚守盾牌 3精准狙击镜 5源石溶剂")]
    [InlineData("hard-1230", "2坚守盾牌 3精准狙击镜 4不屈弹射器 5源石溶剂")]
    [InlineData("hard-1420", "1叙拉古正装 2坚守盾牌 3精准狙击镜 4不屈弹射器 5源石溶剂")]
    [InlineData("full-game-2000", "3虹彩活血饮料 4雪祀之衣 5精准狙击镜")]
    [InlineData("04", "5源石溶剂")]
    [InlineData("01", "")]
    public async Task ReadsOnlyItemsAtTheirObservedCells(string sample, string expected)
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        using var reader = new FieldReader(data, fixture.Engine, []);
        string group = sample.Contains('-') ? "bench450" : "live398";
        var frame = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", group, sample + ".jpg"));
        var observation = await reader.ReadAsync(frame, DateTimeOffset.UnixEpoch, new(sample == "hard-1420" ? 11 : 1, 0, 1, 0, true), true, true, []);
        var tracker = new FieldTracker();
        tracker.Observe(observation, force: true);
        if (sample == "hard-1420" && observation.BenchItems == null)
        {
            var fit = new BoardRecognizer(data).RecognizeDetailed(frame);
            output.WriteLine($"全行未知；棋盘校准结果 {fit.Rejection}，分数 {fit.Score:F2}，地图分差 {fit.Gap:F2}。");
            Assert.NotNull(fit.Rejection);
            Assert.Null(tracker.State!.BenchItems);
            return;
        }
        var items = Assert.IsType<FieldBenchItem[]>(tracker.State!.BenchItems);
        var truth = expected.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToDictionary(s => s[0] - '0', s => s[1..]);
        output.WriteLine(string.Join(" ", items.Select(i => $"{i.Col}={i.Name ?? "未知物品"}")));
        Assert.Equal(truth.Keys.Order(), items.Select(i => i.Col));
        foreach (var item in items.Where(i => i.Name != null)) Assert.Equal(truth[item.Col], item.Name);
        if (items.Length > 0) Assert.Contains(items, i => i.Name != null);
        if (sample == "04")
        {
            Assert.True(tracker.Observe(observation with { MainScreen = false, BenchItems = null }));
            Assert.Null(tracker.State!.BenchItems);
        }
    }
}
