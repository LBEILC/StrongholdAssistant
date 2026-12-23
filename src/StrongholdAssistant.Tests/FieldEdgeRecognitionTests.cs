using System.Drawing;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Services;

namespace StrongholdAssistant.Tests;

public sealed class FieldEdgeRecognitionTests
{
    private static string Data => Path.Combine(AppContext.BaseDirectory, "data");
    private static Bitmap Frame(string name) => new(Path.Combine(AppContext.BaseDirectory, "TestData", name));

    // 雪地休整画面的局部裁片，保留原坐标，外围覆黑。游戏画面归上海鹰角网络所有。
    [Theory]
    [InlineData("field-snow-front.png", 3, 4)] // 旅骨、仇白
    [InlineData("field-snow-back.png", 4, 1)]  // 背向的水月、镜匠
    public void SmallCyanBadgesKeepTheirOwnCells(string file, int left, int right)
    {
        using var reader = new FieldReader(Data, null!, []);
        using var frame = Frame(file);
        var cells = reader.ReadCells(frame, null, true);
        Assert.Equal(left, cells[new("board", 1, 3)]);
        Assert.Equal(right, cells[new("board", 2, 3)]);
        Assert.Equal(2, cells.Count(p => p.Value > 0));
    }

    [Fact]
    public void CovenantRimAndBodyMustBothBeVisible()
    {
        using var reader = new FieldReader(Data, null!, []) { KnownMap = "m11" };
        using var frame = Frame("field-snow-rim.png");
        var cells = reader.ReadCells(frame, null, true);
        var water = new FieldCell("board", 4, 0);
        var mirror = new FieldCell("board", 5, 0);
        Assert.Equal(4, cells[water]);
        Assert.Equal(1, cells[mirror]);
        Assert.Equal(0, cells[new("board", 2, 0)]);
        Assert.Equal(1, cells[new("bench", 9, 0)]);
        Assert.Equal(0, cells[new("bench", 10, 0)]);

        // 左边只留水月的角标，右边只留镜匠的身体。
        using (var g = Graphics.FromImage(frame))
        {
            g.FillRectangle(Brushes.Black, 1040, 185, 112, 123);
            g.FillRectangle(Brushes.Black, 1130, 125, 60, 58);
        }
        var covered = reader.ReadCells(frame, null, true);
        Assert.Equal(0, covered[water]);
        Assert.Equal(0, covered[mirror]);
    }

    [Fact]
    public void CursorOverLastBenchSlotLeavesItUnobserved()
    {
        using var reader = new FieldReader(Data, null!, []);
        using var frame = Frame("field-47.jpg");
        var last = new FieldCell("bench", 10, 0);
        Assert.Equal(1, reader.ReadCells(frame, null, true)[last]);
        var (x, y) = reader.OverlayGeometry!.Anchors[last];
        var cells = reader.ReadCells(frame, null, true, [new RectangleF((float)x, (float)y, .01f, .02f)]);
        Assert.DoesNotContain(last, cells.Keys);
        Assert.Equal(1, cells[new("bench", 9, 0)]);
    }
}
