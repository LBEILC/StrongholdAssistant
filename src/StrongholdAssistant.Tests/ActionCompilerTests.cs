using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ASPAssistant.Core.Control;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Services;
using ASPAssistant.Tests.Services;

namespace StrongholdAssistant.Tests;

[Collection("Native OCR")]
public class ActionCompilerTests(EnemyRecognitionFixture fixture)
{
    private static string Data => Path.Combine(AppContext.BaseDirectory, "data");
    private static ControlFrame Load(string path)
    {
        byte[] image = File.ReadAllBytes(path);
        using var stream = new MemoryStream(image);
        using var bmp = new Bitmap(stream);
        return new(image, bmp.Width, bmp.Height, null, null, false);
    }
    private static ControlFrame Sample(string name) => Load(Path.Combine(AppContext.BaseDirectory, "TestData", name));
    private static ControlFrame EmulateSize(ControlFrame source)
    {
        using var stream = new MemoryStream(source.Image);
        using var original = new Bitmap(stream);
        using var resized = new Bitmap(original, 1763, 992);
        using var output = new MemoryStream();
        resized.Save(output, ImageFormat.Png);
        return source with { Image = output.ToArray(), Width = 1763, Height = 992 };
    }
    private static void Preview(string label, ControlFrame frame, CompiledAction plan)
    {
        if (Environment.GetEnvironmentVariable("CONTROL_PREVIEWS") is not { } folder) return;
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, label + ".png"), ControlPreview.Render(frame, plan));
    }

    [Theory]
    [InlineData("field-47.jpg", false, 1700, 681, 1490, 682, 640, 808, 1695, 124, 2)]
    [InlineData("shop-ui100-2000x1125.png", false, 1745, 660, 1500, 660, 512, 810, 1755, 135, 2)]
    [InlineData("shop-closure-round1-1600x1024.png", false, 1415, 692, 1230, 692, 533, 801, 1410, 100, 2)]
    [InlineData("field-47.jpg", true, 1560, 625, 1360, 625, 584, 738, 1560, 111, 2)]
    public void ButtonsAndCardLandInsideMeasuredBoxes(string file, bool resized,
        int rx, int ry, int fx, int fy, int ux, int uy, int cx, int cy, int slot)
    {
        var frame = Sample(file);
        if (resized) frame = EmulateSize(frame);
        string label = resized ? "1763x992" : Path.GetFileNameWithoutExtension(file);
        using var compiler = new ActionCompiler(fixture.Engine, Data);
        void Check(GameAction action, string key, Rectangle box)
        {
            var r = compiler.Compile(action, frame);
            Assert.True(r.Plan is not null, r.Problem);
            var tap = Assert.IsType<TapStep>(r.Plan.Steps[0]);
            if (action is UpgradeAction) Assert.Equal(new InputStep[] { tap, new WaitStep(400), tap }, r.Plan.Steps);
            else Assert.Single(r.Plan.Steps);
            Assert.True(box.Contains((int)(tap.X * frame.Width), (int)(tap.Y * frame.Height)),
                $"{file} {key} 点 ({tap.X * frame.Width:F0},{tap.Y * frame.Height:F0})，预期 {box}");
            Preview(label + "-" + key, frame, r.Plan);
            var keyboard = compiler.Compile(action, frame with { Keyboard = true });
            Assert.All(keyboard.Plan!.Steps.OfType<KeyStep>(), step => Assert.Equal(new KeyStep(key), step));
            Preview(label + "-key-" + key, frame, keyboard.Plan);
        }
        double s = frame.Width / 1920d;
        Rectangle Box(int x, int y, int w, int h) => new(x, y, (int)(w * s), (int)(h * s));
        Check(new RefreshAction(), "D", Box(rx, ry, 205, 88));
        Check(new FreezeAction(true), "S", Box(fx, fy, 203, 88));
        Check(new UpgradeAction(), "G", Box(ux, uy, 170, 270));
        Check(new ReadyAction(), "C", Box(cx, cy, 198, 63));
        var purchase = compiler.Compile(new BuyAction(slot), frame with { BenchFree = 1 });
        Assert.True(purchase.Plan is not null, purchase.Problem);
        using var stream = new MemoryStream(frame.Image);
        using var bmp = new Bitmap(stream);
        var card = ShopLayout.Card(slot, frame.Width, frame.Height, GameUiScale.Shop(bmp), GameShopTheme.Closure);
        var clicks = purchase.Plan.Steps.OfType<TapStep>().ToArray();
        Assert.Equal(2, clicks.Length);
        Assert.All(clicks, t => Assert.True(card.Contains((float)(t.X * frame.Width), (float)(t.Y * frame.Height))));
        Preview(label + "-buy", frame, purchase.Plan);
        Assert.Equal("mismatch", compiler.Compile(new BuyAction(slot, "不相符的名字"), frame).Reason);
    }

    [Fact]
    public void PurchaseOpensClosedShopBeforeConsultingTheVisibleCard()
    {
        using var compiler = new ActionCompiler(fixture.Engine, Data);
        var open = Sample("field-47.jpg");
        // 在同一休整帧隐藏商店区，隔离展开商店与读取卡名这两个阶段。
        using var input = new MemoryStream(open.Image);
        using var board = new Bitmap(input);
        using (var graphics = Graphics.FromImage(board))
        {
            int top = board.Height * 72 / 100;
            graphics.FillRectangle(Brushes.Black, 0, top, board.Width, board.Height - top);
        }
        using var output = new MemoryStream();
        board.Save(output, ImageFormat.Png);
        var closed = open with { Image = output.ToArray() };
        var buy = new BuyAction(2, "旧快照中的卡名");
        var first = compiler.Compile(buy, closed);
        Assert.True(first.Plan?.Continue, first.Problem);
        Assert.Single(first.Plan!.Steps.OfType<TapStep>());
        Assert.True(compiler.Verify(buy, closed, open).Ok);
        Assert.Equal("mismatch", compiler.Compile(buy, open).Reason);
    }

    [Theory]
    [InlineData("strategy-selection.jpg")]
    [InlineData("mumu-solo-opening-1763x992.png")]
    public void OpeningRejectsBuy(string name)
    {
        using var compiler = new ActionCompiler(fixture.Engine, Data);
        Assert.Equal("screen", compiler.Compile(new BuyAction(2), Sample(name)).Reason);
    }

    [Fact]
    public void RefusedPurchaseReportsTheObservedShop()
    {
        using var compiler = new ActionCompiler(fixture.Engine, Data);
        var frame = Sample("field-47.jpg") with { PlayerFeedback = true, BenchFree = 0 };
        var refused = compiler.Compile(new BuyAction(2, "与画面不符"), frame);
        Assert.Equal("mismatch", refused.Reason);
        var reading = Assert.IsType<BatchReading>(frame.Reading);
        Assert.NotNull(reading.Money);
        Assert.Equal(0, reading.BenchFree);
        Assert.Equal(6, reading.Shop.Length);
        Assert.False(reading.Shop[2]?.Sold);
        Assert.False(string.IsNullOrEmpty(reading.Shop[2]?.Name));
    }

    private ControlFrame RecognizeField(ControlFrame frame)
    {
        using var reader = new FieldReader(Data, fixture.Engine, []);
        using var stream = new MemoryStream(frame.Image);
        using var image = new Bitmap(stream);
        bool shop = ShopLayout.HasCards(image, GameUiScale.Shop(image), GameShopTheme.Closure);
        var obs = reader.ReadAsync(frame.Image, DateTimeOffset.UnixEpoch, new(1, null, null, null, true), true, shop, []).GetAwaiter().GetResult();
        var units = obs.Cells.Where(c => c.Value > 0).Select(c => new FieldUnit(c.Key.Zone, c.Key.Col, c.Key.Row, c.Value, null, null)).ToArray();
        return frame with { Field = new(obs.MapId, 1, "", units, []) { BenchItems = obs.BenchItems } };
    }

    [Fact]
    public void EquipmentPurchaseUsesTheNamedItemOnTheBoard()
    {
        var before = RecognizeField(Sample("hammer457-before.jpg"));
        var after = RecognizeField(Sample("hammer457-after.jpg"));
        Assert.Contains(after.Field!.BenchItems!, item => item.Name == "维式重锤");
        using var compiler = new ActionCompiler(fixture.Engine, Data);
        var buy = new BuyAction(2, "维式重锤");
        Assert.True(compiler.Verify(buy, before, after).Ok);
        Assert.False(compiler.Verify(buy, before, before).Ok);
    }

    [Fact]
    public void PurchaseRejectsFullOrUnknownBenchBeforeClickingOperator()
    {
        var actual = Sample("capacity457-full.jpg");
        var detail = Sample("capacity457-detail.jpg");
        var shop = Sample("mimic457-before.jpg");
        using var compiler = new ActionCompiler(fixture.Engine, Data);
        var water = new BuyAction(1, "水灯心");
        Assert.Contains("10/10", compiler.Compile(water, actual with { BenchFree = 2 }).Problem);
        Assert.Contains("10/10", compiler.Compile(new BuyAction(2), shop with { BenchFree = 0 }).Problem);
        Assert.Contains("未知", compiler.Compile(new BuyAction(2), shop).Problem);
        Assert.NotNull(compiler.Compile(new BuyAction(0, "拟态物质"), shop with { BenchFree = 0 }).Plan);
        var rejected = compiler.Verify(water, actual, detail);
        Assert.False(rejected.Ok);
        Assert.Equal(1648, Math.Round(rejected.Dismiss!.X * actual.Width));
        Assert.Equal(474, Math.Round(rejected.Dismiss.Y * actual.Height));
        Assert.Null(compiler.Verify(water, detail, detail).Dismiss);
    }

    [Fact]
    public void PaidEquipmentInClearlyEmptySlotIsVerifiedWithUnreadInventory()
    {
        var before = Sample("mimic457-before.jpg");
        var after = Sample("mimic457-after.jpg");
        using var compiler = new ActionCompiler(fixture.Engine, Data);
        var buy = new BuyAction(0, "拟态物质");
        Assert.True(compiler.Verify(buy, before, after).Ok);
        Assert.False(compiler.Verify(buy, before, before).Ok);
    }

    [Fact]
    public void MergeAndFreeRewardBothReturnToConfirmedShopStates()
    {
        var before = RecognizeField(Sample("merge457-before.jpg"));
        var rewards = RecognizeField(Sample("merge457-reward.jpg"));
        var claimed = RecognizeField(Sample("merge457-claimed.jpg"));
        using var compiler = new ActionCompiler(fixture.Engine, Data);
        Assert.True(compiler.Verify(new BuyAction(4, "摆渡人"), before, rewards).Ok);
        Assert.True(compiler.Verify(new BuyAction(3, "黍"), rewards, claimed).Ok);
        Assert.False(compiler.Verify(new BuyAction(3, "黍"), rewards, rewards).Ok);
    }

    [Theory]
    [InlineData("move457-r1.jpg", 1, 1, "board", 5, 2, .66, .72, .48, .55)]
    [InlineData("move457-r6.jpg", 6, 5, "bench", 1, 0, .08, .13, .83, .90)]
    public void BoardDragReleasesInsideTheZoomedTarget(string image, int round, int fromCol,
        string zone, int col, int row, double xMin, double xMax, double yMin, double yMax)
    {
        var from = new FieldCell("board", fromCol, 2);
        var frame = Sample(image) with
        {
            Field = new(null, round, "", [new("board", from.Col, from.Row, 1, "拜松", null)], []),
            State = new MatchState { ModeId = MatchFact<string?>.Of("mode_single_9") }
        };
        using var compiler = new ActionCompiler(fixture.Engine, Data);
        var result = compiler.Compile(new MoveAction(from, new(zone, col, row), Expect: "拜松"), frame);
        Assert.True(result.Plan != null, result.Problem);
        var drag = Assert.IsType<DragStep>(result.Plan.Steps[0]);
        Assert.InRange(drag.X2, xMin, xMax);
        Assert.InRange(drag.Y2, yMin, yMax);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DragStartsOnBenchOperator(bool resized)
    {
        var image = Sample("field-47.jpg");
        var frame = RecognizeField(resized ? EmulateSize(image) : image);
        using var compiler = new ActionCompiler(fixture.Engine, Data);
        var bench = new FieldCell("bench", 10, 0);
        var move = new MoveAction(bench, new("board", 4, 2), "right");
        var r = compiler.Compile(move, frame);
        Assert.True(r.Plan is not null, r.Problem);
        var d = Assert.IsType<DragStep>(r.Plan.Steps[0]);
        Assert.InRange(d.X1 * 1920, 1330, 1420);
        Assert.InRange(d.Y1 * 1080, 655, 752);
        string label = resized ? "1763x992" : "field-47";
        Preview(label + "-bench10-move", frame, r.Plan);
        var sell = compiler.Compile(new SellAction(bench), frame);
        Preview(label + "-bench10-sell", frame, sell.Plan!);
    }

    [Theory]
    [InlineData("shop-ui100-2000x1125.png")]
    [InlineData("shop-closure-round1-1600x1024.png")]
    public void EmptyBoardAndAlreadyReachedTargets(string file)
    {
        var frame = Sample(file) with { Field = new(null, 1, "", [new("bench", 9, 0, 1, "慕斯", null)], []) };
        using var compiler = new ActionCompiler(fixture.Engine, Data);
        var stale = new MoveAction(new("bench", 9, 0), new("board", 5, 3), Expect: "慕斯");
        Assert.Equal("mismatch", compiler.Compile(stale, frame).Reason);
        Assert.Empty(compiler.Compile(new FreezeAction(false), frame).Plan!.Steps);
        Assert.Empty(compiler.Compile(new ReadyAction(false), frame).Plan!.Steps);
    }

    [Fact]
    public void FreezeChecksCurrentButtonAndCardSnowBeforeToggling()
    {
        var open = Sample("freeze457-open.jpg");
        var frozen = Sample("freeze457-ice.jpg");
        using var compiler = new ActionCompiler(fixture.Engine, Data);
        var action = new FreezeAction(true);
        Assert.Single(compiler.Compile(action, open).Plan!.Steps);
        Assert.Empty(compiler.Compile(action, frozen).Plan!.Steps);
        Assert.True(compiler.Verify(action, open, frozen).Ok);
        Assert.False(compiler.Verify(action, open, open).Ok);

        // 冻结卡面仍在，按钮文字被挡住或与雪花矛盾时，不能再点开关。
        using var source = new MemoryStream(frozen.Image);
        using var plain = new MemoryStream(open.Image);
        using var board = new Bitmap(source);
        using var normal = new Bitmap(plain);
        var button = new Rectangle(1440, 640, 235, 95);
        ControlFrame Snapshot()
        {
            using var output = new MemoryStream();
            board.Save(output, ImageFormat.Png);
            return frozen with { Image = output.ToArray() };
        }
        using (var g = Graphics.FromImage(board)) g.FillRectangle(Brushes.Black, button);
        Assert.Empty(compiler.Compile(action, Snapshot()).Plan!.Steps);
        using (var g = Graphics.FromImage(board)) g.DrawImage(normal, button, button, GraphicsUnit.Pixel);
        Assert.Equal("mismatch", compiler.Compile(action, Snapshot()).Reason);
    }

    [Fact]
    public void CustomSelectionKeepsRequestedCardsAlreadyHighlighted()
    {
        var frame = Sample("custom-picks-solo-selecting-2v2.png");
        using var compiler = new ActionCompiler(fixture.Engine, Data);
        var action = new PickCustomAction(5, ["结城理", "凯尔希·思衡托"]);
        var r = compiler.Compile(action, frame);
        Assert.True(r.Plan is not null, r.Problem);
        var confirm = Assert.IsType<TapStep>(Assert.Single(r.Plan.Steps));
        Assert.True(confirm.X > .8 && confirm.Y > .85);
        Preview("custom-picks-solo-confirm", frame, r.Plan);
        Assert.True(compiler.Verify(action, frame, Sample("custom-picks-solo-final-2v2.png")).Ok);
    }

    [Theory]
    [InlineData("buy")]
    [InlineData("move")]
    [InlineData("refresh")]
    [InlineData("ready")]
    public void RecordedTransitionHasDirection(string name)
    {
        string? root = Environment.GetEnvironmentVariable("CONTROL_PAIRS");
        if (root is null || !File.Exists(Path.Combine(root, name + "-before.png")) || !File.Exists(Path.Combine(root, name + "-after.png"))) return;
        var before = Load(Path.Combine(root, name + "-before.png"));
        var after = Load(Path.Combine(root, name + "-after.png"));
        GameAction action = name switch
        {
            "buy" => new BuyAction(5, "灰喉"),
            "move" => new MoveAction(new("bench", 9, 0), new("board", 5, 3), "right"),
            "refresh" => new RefreshAction(),
            _ => new ReadyAction()
        };
        if (action is MoveAction) { before = RecognizeField(before); after = RecognizeField(after); }
        using var compiler = new ActionCompiler(fixture.Engine, Data);
        Assert.True(compiler.Verify(action, before, after).Ok, $"{name} 正向");
        Assert.False(compiler.Verify(action, after, before).Ok, $"{name} 倒序");
        Assert.False(compiler.Verify(action, before, before).Ok, $"{name} 同帧");
    }

    [Theory]
    [InlineData("""{"type":"buy","slot":2,"expect":"深靛"}""")]
    [InlineData("""{"type":"sell","from":{"zone":"bench","col":3,"row":0}}""")]
    [InlineData("""{"type":"refresh"}""")]
    [InlineData("""{"type":"freeze","on":false}""")]
    [InlineData("""{"type":"upgrade"}""")]
    [InlineData("""{"type":"move","from":{"zone":"bench","col":1,"row":0},"to":{"zone":"board","col":0,"row":1},"facing":"left","expect":"深靛"}""")]
    [InlineData("""{"type":"face","at":{"zone":"board","col":1,"row":2},"facing":"up"}""")]
    [InlineData("""{"type":"ready","on":true}""")]
    [InlineData("""{"type":"pickStrategy","strategyId":"band_mech"}""")]
    [InlineData("""{"type":"pickAdapt","index":0}""")]
    [InlineData("""{"type":"pickCustom","tier":5,"operators":["深靛"]}""")]
    public void JsonMatchesWireAction(string json)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        var action = JsonSerializer.Deserialize<GameAction>(json, options);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), JsonSerializer.SerializeToNode(action, options)));
        Assert.Equal(new ReadyAction(), JsonSerializer.Deserialize<GameAction>("""{"type":"ready"}""", options));
    }
}
