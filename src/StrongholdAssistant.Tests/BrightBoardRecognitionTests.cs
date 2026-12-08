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
}
