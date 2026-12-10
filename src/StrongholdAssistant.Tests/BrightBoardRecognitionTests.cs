using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Services;
using Moq;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public class BrightBoardRecognitionTests
{
    private static string Data => Path.Combine(AppContext.BaseDirectory, "data");
    private static byte[] Frame(string file) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", file));

    [Theory]
    [InlineData("board-bright-palace.jpg", "m10")]
    [InlineData("field-bright-sand.jpg", "m03")]
    public void BrightGroundRecoversMapAndProjectsFrontRowCell(string file, string map)
    {
        var recognizer = new BoardRecognizer(Data);
        var bytes = Frame(file);
        foreach (var knownMap in new string?[] { null, map })
        {
            var result = recognizer.RecognizeDetailed(bytes, knownMap, BoardCamera.Expanded);
            var match = Assert.IsType<BoardMatch>(result.Match);
            Assert.Equal(map, match.MapId);
            // 两张原图的 (3,3) 都在同一条可见地板接缝上方。
            var cell = match.Projection.Project(3.5, 3.5);
            Assert.InRange(cell.X, .525, .54);
            Assert.InRange(cell.Y, .485, .505);
        }
    }

    [Fact]
    public void DragPreviewStillRejectsEvenWithKnownMap()
    {
        var recognizer = new BoardRecognizer(Data);
        var frame = Frame("board-bright-drag.jpg");
        Assert.Null(recognizer.Recognize(frame));
        Assert.Null(recognizer.Recognize(frame, "m10", BoardCamera.Collapsed));
    }

    [Fact]
    public async Task ManualScanReadsFourAdjacentUnitsWithIntermediateBadgeSize()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var api = await HostApi.CreateAsync(Data, directory.FullName);
            var ocr = new Mock<IOcrEngine>();
            api.CreateShopReader(ocr.Object);
            api.InitializeField(Data, ocr.Object);
            var state = await api.RecognizeFieldFrameAsync(Frame("field-bright-sand.jpg"), DateTimeOffset.UnixEpoch,
                new(3, null, null, null, true), true, true, []);
            Assert.Equal("m03", state.MapId);
            var board = state.Units.Where(u => u.Zone == "board").OrderBy(u => u.Col);
            Assert.Equal(new (int, int, string?)[] { (3, 3, "镜匠"), (4, 3, "霜叶"), (5, 3, "野鬃"), (6, 3, "暴躁铁皮") },
                board.Select(u => (u.Col, u.Row, u.Operator)));
        }
        finally { directory.Delete(true); }
    }

    // 整张图各通道同加减；再在随机的棋盘格上画不透明的“干员”（身体加头），盖住那一格和上一格的部分颜色采样。
    private static byte[] Edit(byte[] image, BoardProjection projection, int units, int seed, int red = 0, int green = 0, int blue = 0)
    {
        using var stream = new MemoryStream(image);
        using var source = new Bitmap(stream);
        using var bitmap = source.Clone(new Rectangle(0, 0, source.Width, source.Height), PixelFormat.Format24bppRgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
        var bytes = new byte[data.Stride * bitmap.Height];
        Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
            {
                int i = y * data.Stride + x * 3;
                bytes[i] = (byte)Math.Clamp(bytes[i] + blue, 0, 255);
                bytes[i + 1] = (byte)Math.Clamp(bytes[i + 1] + green, 0, 255);
                bytes[i + 2] = (byte)Math.Clamp(bytes[i + 2] + red, 0, 255);
            }
        Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
        bitmap.UnlockBits(data);
        var random = new Random(seed);
        var palette = new[] { Color.FromArgb(35, 32, 40), Color.FromArgb(190, 45, 50), Color.FromArgb(235, 232, 225),
            Color.FromArgb(45, 70, 170), Color.FromArgb(120, 60, 140), Color.FromArgb(30, 120, 80), Color.FromArgb(200, 160, 60) };
        var cells = Enumerable.Range(0, 35).Select(i => (Col: i % 7, Row: i / 7)).OrderBy(_ => random.Next()).Take(units).ToList();
        using (var g = Graphics.FromImage(bitmap))
            foreach (var (col, row) in cells)
            {
                var center = projection.Project(col + .5, row + .5);
                var left = projection.Project(col, row + .5);
                var right = projection.Project(col + 1, row + .5);
                float w = (float)Math.Abs(right.X - left.X) * bitmap.Width;
                float cx = (float)center.X * bitmap.Width, cy = (float)center.Y * bitmap.Height;
                using var body = new SolidBrush(palette[random.Next(palette.Length)]);
                using var head = new SolidBrush(palette[random.Next(palette.Length)]);
                g.FillEllipse(body, cx - w * .42f, cy - w * .75f, w * .84f, w * 1.15f);
                g.FillEllipse(head, cx - w * .25f, cy - w * 1.1f, w * .5f, w * .5f);
            }
        using var output = new MemoryStream();
        bitmap.Save(output, ImageFormat.Png);
        return output.ToArray();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void BrightSandWithMoreUnitsStillFindsTheMap(int seed)
    {
        // 现有的变亮样图（m03，前排已有 4 名干员）再站 6 名：v1.3.15 的复核在 6 个种子里只认得出 1 个。
        var recognizer = new BoardRecognizer(Data);
        var frame = Frame("field-bright-sand.jpg");
        var image = Edit(frame, recognizer.Recognize(frame)!.Projection, 6, seed);
        foreach (var knownMap in new string?[] { null, "m03" })
        {
            var result = recognizer.RecognizeDetailed(image, knownMap, BoardCamera.Expanded);
            var match = Assert.IsType<BoardMatch>(result.Match);
            Assert.Equal("m03", match.MapId);
            // 遮挡后，(3,3) 仍应落在原图的地板接缝上方。
            var cell = match.Projection.Project(3.5, 3.5);
            Assert.InRange(cell.X, .525, .54);
            Assert.InRange(cell.Y, .485, .505);
            Assert.True(result.Score > 11, $"原始分数 {result.Score:F1}"); // 诊断仍是未经校色的分数：确实由变亮复核认出
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void BrightenedCrowdedDesertKeepsMapAndGrid(int seed)
    {
        // 原色的 m06 样图整体加亮到相对参考色约 +15,+18,+22（介于 PC 端 m06 与 m11 的实测偏色之间），再站 6 名干员。
        var recognizer = new BoardRecognizer(Data);
        var frame = Frame("board-desert_camo_expanded.bmp");
        var original = recognizer.Recognize(frame)!.Projection;
        var image = Edit(frame, original, 6, seed, 15, 18, 22);
        foreach (var knownMap in new string?[] { null, "m06" })
        {
            var result = recognizer.RecognizeDetailed(image, knownMap);
            var match = Assert.IsType<BoardMatch>(result.Match);
            Assert.Equal("m06", match.MapId);
            Assert.Equal(BoardCamera.Expanded, match.Camera);
            var (x, y) = match.Projection.Project(3.5, 3.5);
            var (ox, oy) = original.Project(3.5, 3.5);
            Assert.InRange(x - ox, -.004, .004);
            Assert.InRange(y - oy, -.004, .004);
        }
    }

    [Theory]
    [InlineData(-10, 25, -10)] // 偏绿：放人时的高亮
    [InlineData(0, 30, 0)]
    [InlineData(-20, -20, -20)] // 整体变暗：暗幕
    public void GreenHighlightAndDimmingAreStillRejected(int red, int green, int blue)
    {
        var recognizer = new BoardRecognizer(Data);
        var frame = Frame("field-411-m06-duplicates.png");
        var image = Edit(frame, recognizer.Recognize(frame)!.Projection, 0, 1, red, green, blue);

        Assert.Null(recognizer.RecognizeDetailed(image).Match);
        Assert.Null(recognizer.Recognize(image, "m06", null));
    }

    // 玩家自己的 PC 端截图只从指定的绝对目录读取，不进入仓库和发布包（同 BoardColorOffsetTests）。
    // 2026-12-08 PC 客户端更新后的休整期截图：m06 十张（一张为手动截图），m10 十张（9～13 回合），m11 一张，人多（场上 8 人、整备区 10 人，商店开着）的 m03 一张。
    // 前 9 张 m06 与 m10 取自助手的 diagnostics\board（只保留最近 30 张，需另存）。
    public static readonly TheoryData<string, string> PcBrightFrames = new()
    {
        { "board-now.png", "m06" },
        { "20261208-0554429709161.png", "m06" },
        { "20261208-0556188268476.png", "m06" },
        { "20261208-0556414009144.png", "m06" },
        { "20261208-0558120443570.png", "m06" },
        { "20261208-0559174333530.png", "m06" },
        { "20261208-0607310793472.png", "m06" },
        { "20261208-0616275196942.png", "m06" },
        { "20261208-0618053700221.png", "m06" },
        { "20261208-0626514087468.png", "m06" },
        { "20261208-0935022316482.png", "m10" },
        { "20261208-0936314315133.png", "m10" },
        { "20261208-0937168405276.png", "m10" },
        { "20261208-0937399896150.png", "m10" },
        { "20261208-0940501233553.png", "m10" },
        { "20261208-0942017193875.png", "m10" },
        { "20261208-0943484095098.png", "m10" },
        { "20261208-0944527762403.png", "m10" },
        { "20261208-0948300801548.png", "m10" },
        { "20261208-0949307410435.png", "m10" },
        { "board-new.png", "m11" },
        { "board-crowd.png", "m03" },
    };

    public sealed class PcBrightTheoryAttribute : TheoryAttribute
    {
        public PcBrightTheoryAttribute()
        {
            var directory = Environment.GetEnvironmentVariable("STRONGHOLD_BOARD_PC_BRIGHT");
            if (directory is null || !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory)
                || PcBrightFrames.Any(row => !File.Exists(Path.Combine(directory, (string)row[0]))))
                Skip = "未提供 PC 端变亮棋盘样图的绝对目录（STRONGHOLD_BOARD_PC_BRIGHT）";
        }
    }

    [PcBrightTheory]
    [MemberData(nameof(PcBrightFrames))]
    public void RealPcRestFramesFindTheMap(string file, string map)
    {
        var image = File.ReadAllBytes(Path.Combine(Environment.GetEnvironmentVariable("STRONGHOLD_BOARD_PC_BRIGHT")!, file));
        var recognizer = new BoardRecognizer(Data);
        // 场上识别每次开关商店都会清掉棋盘缓存、用本局地图重认，所以地图已知时也要认得出。
        foreach (var knownMap in new string?[] { null, map })
        {
            var result = recognizer.RecognizeDetailed(image, knownMap);
            Assert.True(result.Match?.MapId == map,
                $"{(knownMap is null ? "地图未知" : "已知地图")}：{result.Rejection ?? "认成 " + result.Match?.MapId} {result.MapId} 分数 {result.Score:F1}");
        }
    }
}
