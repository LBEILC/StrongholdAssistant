using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;
using ASPAssistant.Core.Services;
using Moq;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public sealed class RosterRecoveryTests
{
    private static string Data => Path.Combine(AppContext.BaseDirectory, "data");
    private const string Header = "选配助战 30/30 自选编队 12/12";
    private static Bitmap Page() => new(Path.Combine(AppContext.BaseDirectory, "TestData", "roster-left-end-1920x1080.jpg"));

    private static Task<RosterReading?> Read(Bitmap page, string[] names, string header = Header, string filter = "")
    {
        var ocr = new Mock<IOcrEngine>();
        int index = -1;
        ocr.Setup(o => o.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns((byte[] _, int x, int y, int w, int h) => Task.FromResult<IReadOnlyList<OcrTextResult>>(
                [new(y == 248 ? names[++index] : x == 250 ? header : filter, (x, y, w, h))]));
        ocr.Setup(o => o.RecognizeLineAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .Returns(() => Task.FromResult<IReadOnlyList<OcrTextResult>>([new(names[index], (17, 249, 160, 30))]));
        using var stream = new MemoryStream();
        page.Save(stream, ImageFormat.Png);
        return new RosterReader(ocr.Object, Data).ReadAsync(stream.ToArray());
    }

    [Fact]
    public async Task CoveredHeaderStillRequiresBothCountersAndClosedFilter()
    {
        const string covered = "选配助战 30/30 14.6 1.72/12 息选编队";
        using var page = Page();
        var names = "拜松,矩,风絮,乌有,余,仇白,黍,老鲤,赤刃明霄陈,斩业星熊".Split(',');
        var result = await Read(page, names, covered);
        Assert.NotNull(result);
        Assert.Equal(names, result.Cards.Select(c => c.Operator.Name));
        Assert.Null(result.SquadCount);
        Assert.Null(await Read(page, [], "选配助战 息选编队 12/12"));
        Assert.Null(await Read(page, [], "干员 等级 12/12"));
        var error = await Assert.ThrowsAsync<IOException>(() => Read(page, [], covered, "收起 ALL"));
        Assert.Equal("先关掉右侧的盟约筛选", error.Message);
    }

    // 在真实网格内按产品坐标合成头像和技能，不需要玩家截图。
    private static string[] DrawCards(Bitmap page, int outfit, params (string SkinOwner, string SkillOwner)[] cards)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Data, "codex_extra.json")));
        var ops = doc.RootElement.GetProperty("operators");
        var templates = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, int[]>>>(
            File.ReadAllText(Path.Combine(Data, "roster_templates.json")))!;
        using var g = Graphics.FromImage(page);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        void Draw(int[] values, Rectangle box)
        {
            using var patch = new Bitmap(24, 24);
            for (int i = 0; i < values.Length; i++)
                patch.SetPixel(i % 24, i / 24, Color.FromArgb(values[i], values[i], values[i]));
            g.DrawImage(patch, box);
        }
        var ids = new List<string>();
        for (int i = 0; i < cards.Length; i++)
        {
            int x = new[] { 269, 580, 890, 1200, 1510 }[i / 2], y = i % 2 == 0 ? 208 : 559;
            var id = ops.GetProperty(cards[i].SkinOwner).GetProperty("skins")[outfit].GetProperty("id").GetString()!;
            ids.Add(id);
            Draw(templates["skins"][id], new(x + 3, y + 30, 106, 110));
            int row = 0;
            foreach (var skill in ops.GetProperty(cards[i].SkillOwner).GetProperty("skills").EnumerateArray())
                Draw(templates["skills"][skill.GetProperty("id").GetString()!], new(x + 130, y + 24 + 97 * row++, 72, 72));
        }
        return ids.ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MissingOrTruncatedNamesUseMatchingPortraitAndSkills(int outfit)
    {
        using var page = Page();
        string[] names = ["凛御银灰", "银灰", "浊心斯卡蒂", "斯卡蒂", "电弧", "结城理"];
        var ids = DrawCards(page, outfit, names.Select(n => (n, n)).ToArray());
        var result = await Read(page, ["银灰", "银灰", "浊忄斯卡蒂", "斯卡蒂", "电孤", "", "黍", "老鲤", "赤刃明霄陈", "斩业星熊"]);
        Assert.NotNull(result);
        Assert.Equal(12, result.SquadCount);
        Assert.Equal(names, result.Cards.Take(6).Select(c => c.Operator.Name));
        Assert.Equal(ids, result.Cards.Take(6).Select(c => c.Operator.Skin));
        Assert.Empty(result.UnknownNames);
    }

    [Fact]
    public async Task SuffixAloneWrongSkillsAndUnownedPrototypesDoNotAddOperators()
    {
        using var page = Page();
        DrawCards(page, 0, ("凛御银灰", "拜松"), ("电弧", "淬羽赫默"), ("Sharp", "斯卡蒂"), ("Raidian", "浊心斯卡蒂"),
            ("Raidian", "电弧"), ("浊心斯卡蒂", "斯卡蒂"));
        var result = await Read(page, ["错银灰", "电孤", "", "浊忄斯卡蒂", "电弧", "斯卡蒂", "黍", "老鲤", "赤刃明霄陈", "斩业星熊"]);
        Assert.NotNull(result);
        Assert.Equal(6, result.UnknownNames.Length);
        Assert.Equal(["黍", "老鲤", "赤刃明霄陈", "斩业星熊"], result.Cards.Select(c => c.Operator.Name));
    }

    private static RosterCard Card(string name, bool custom = false) =>
        new(new(name, null, null, null, null, ""), custom, 0, 0, 0, 0, "", 0, null, null);

    [Fact]
    public async Task RepeatedOrDisconnectedPagesDoNotShrinkTheLastRoster()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var api = await HostApi.CreateAsync(Data, root);
            api.CompleteRosterScan("failed", [], []);
            Assert.Null(api.ReadRoster().ReadAt);
            var owned = Card("凛御银灰") with
            {
                Operator = new("凛御银灰", "char_1045_svash2@sale#20", "skchr_svash2_2", "", 4, "")
            };
            var first = new RosterReading([Card("银灰", true), owned], 3, 0, []);
            var next = new RosterReading([Card("凛御银灰"), Card("电弧", true), Card("结城理", true)], 3, 0, []);
            void Scan(List<RosterReading> pages, bool complete)
            {
                var previous = api.ReadRoster();
                var seen = new HashSet<string>();
                var squad = new List<string>();
                foreach (var page in pages) api.MergeRoster(page, seen, squad);
                if (complete) api.CheckRosterCoverage(pages, seen, squad, previous);
                else Assert.Throws<IOException>(() => api.CheckRosterCoverage(pages, seen, squad, previous));
                api.CompleteRosterScan(complete ? "end" : "failed", seen, squad);
            }

            Scan([first, next, next], true);
            Assert.Equal(owned.Operator, api.ReadRoster().Operators.Single(o => o.Name == "凛御银灰"));
            Scan([first, first, first], false);
            Scan([first, next with { Cards = [Card("电弧", true), Card("结城理", true)] }], false);
            Scan([first, next with { Cards = [Card("凛御银灰"), Card("电弧", true)] }], false);
            // 自选数正确、翻页有交集，也不能因常规卡读名失败丢掉上轮的凛御银灰。
            Scan([new([Card("银灰", true), Card("电弧", true)], 3, 0, [" (890,208)"]),
                new([Card("电弧", true), Card("结城理", true)], 3, 0, [])], false);
            var saved = (await HostApi.CreateAsync(Data, root)).ReadRoster();
            Assert.Equal(["银灰", "凛御银灰", "电弧", "结城理"], saved.Operators.Select(o => o.Name));
            Assert.Equal(["银灰", "电弧", "结城理"], saved.CustomSquad);

            // 本轮改为原型，旧皮肤和技能不能带入。真正完整的新名单仍会移除上轮自选。
            var prototype = owned with { Operator = new("凛御银灰", null, null, null, null, "", Prototype: "郁金香") };
            Scan([first with { SquadCount = 2 }, new([prototype, Card("电弧", true)], 2, 0, [])], true);
            Assert.Equal(prototype.Operator, api.ReadRoster().Operators.Single(o => o.Name == "凛御银灰"));
            Assert.DoesNotContain(api.ReadRoster().Operators, o => o.Name == "结城理");
            Assert.Equal(["银灰", "电弧"], api.ReadRoster().CustomSquad);
        }
        finally { Directory.Delete(root, true); }
    }
}
