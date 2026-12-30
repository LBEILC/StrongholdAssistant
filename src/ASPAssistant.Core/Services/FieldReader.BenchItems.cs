using ASPAssistant.Core.Models;
using OpenCvSharp;

namespace ASPAssistant.Core.Services;

public sealed partial class FieldReader
{
    private sealed record ItemTemplate(string Name, int Tier, Mat Color, Mat Mask, int Pixels);
    private readonly Lazy<List<ItemTemplate>> _itemTemplates;
    private FieldBenchItem[]? _benchItems;
    private readonly List<(int Tier, Mat Glyph)> _itemBadges = [];

    private void AddItemBadge(Pixels pixels, int size, int tier)
    {
        // 装备角标在前排小人上方，外框经常透出背景，只比对框内字形。
        int inset = (int)Math.Round(size * .11);
        int side = size - 2 * inset;
        var gray = new byte[side * side];
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
                gray[y * side + x] = (byte)pixels.Gray(x + inset, y + inset);
        _itemBadges.Add((tier, Mat.FromPixelData(side, side, MatType.CV_8UC1, gray)));
    }

    private FieldBadge? ItemBadge(Mat gray, Rect search)
    {
        using var region = new Mat(gray, search);
        using var scores = new Mat();
        FieldBadge? best = null;
        foreach (var (tier, glyph) in _itemBadges)
        {
            Cv2.MatchTemplate(region, glyph, scores, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(scores, out _, out double score, out _, out var pos);
            if (score >= .82 && (best == null || score > best.Score))
                best = new(search.X + pos.X + glyph.Width / 2, search.Y + pos.Y + glyph.Height / 2, tier, score);
        }
        return best;
    }

    private static List<ItemTemplate> LoadItemTemplates(IEnumerable<Equipment> items)
    {
        var templates = new List<ItemTemplate>();
        foreach (var item in items)
        {
            var path = Path.Combine(PackageLayout.Root, "ui", "assets", "data", "equipment", item.Name + ".webp");
            if (!File.Exists(path)) continue;
            using var original = TemplateImage.Load(path, ImreadModes.Unchanged);
            if (original.Channels() != 4) continue;
            foreach (int size in new[] { 33, 35, 37, 39, 41, 43, 45 })
            {
                using var scaled = original.Resize(new Size(size, size), interpolation: InterpolationFlags.Area);
                var mask = scaled.ExtractChannel(3);
                Cv2.Threshold(mask, mask, 224, 255, ThresholdTypes.Binary);
                // 下沿常被木板上的干员角标挡住，只比较上部不透明像素。
                using var lower = mask.RowRange((int)(size * .65), size);
                lower.SetTo(Scalar.Black);
                var color = scaled.CvtColor(ColorConversionCodes.BGRA2BGR);
                templates.Add(new(item.Name, item.Tier, color, mask, Cv2.CountNonZero(mask)));
            }
        }
        return templates;
    }

    private string? MatchItem(Mat crop, int tier)
    {
        using var region = crop.Resize(new Size(56, 60), interpolation: InterpolationFlags.Area);
        using var scores = new Mat();
        var errors = new Dictionary<string, double>();
        foreach (var t in _itemTemplates.Value)
        {
            if (t.Tier != tier || t.Pixels < 28) continue;
            Cv2.MatchTemplate(region, t.Color, scores, TemplateMatchModes.SqDiff, t.Mask);
            Cv2.MinMaxLoc(scores, out double min, out _);
            double error = Math.Sqrt(Math.Max(0, min) / (3 * t.Pixels));
            if (error < errors.GetValueOrDefault(t.Name, double.PositiveInfinity)) errors[t.Name] = error;
        }
        var best = errors.OrderBy(p => p.Value).Take(2).ToArray();
        return best.Length == 2 && best[0].Value <= 31 && best[1].Value - best[0].Value >= 9 ? best[0].Key : null;
    }

    private FieldBenchItem[]? ReadBenchItems(Mat image, BoardProjection projection, bool expanded)
    {
        using var gray = image.CvtColor(ColorConversionCodes.BGR2GRAY);
        var items = new List<FieldBenchItem>();
        for (int col = 0; col < 7; col++)
        {
            var center = projection.Project(col + .5, 4.5);
            var edge = projection.Project(col + 1.5, 4.5);
            double tile = Math.Abs(edge.X - center.X) * image.Width;
            double x = center.X * image.Width, y = center.Y * image.Height;
            double bx = x - tile * .35, by = y - (expanded ? 124 : 135);
            var search = new Rect((int)bx - 46, (int)by - 46, 92, 92);
            if (!CoversSprite(image, search)) return null;
            var badge = ItemBadge(gray, search);
            if (badge is null) continue;
            // 实测落地图案位于阶数角标右下，使用角标位置补偿镜头拟合的少量偏移。
            int w = (int)Math.Round(tile), h = (int)Math.Round(tile * 1.05);
            var bounds = new Rect((int)(badge.X + tile * .34 - w / 2),
                (int)(badge.Y + tile * .82 - h / 2), w, h);
            if (!CoversSprite(image, bounds)) return null;
            using var crop = new Mat(image, bounds);
            items.Add(new(col, MatchItem(crop, badge.Tier)));
        }
        return items.ToArray();
    }
}
