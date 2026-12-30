using System.Drawing;
using ASPAssistant.Core.Services;
using OpenCvSharp;
using Size = OpenCvSharp.Size;

namespace ASPAssistant.Core.Control;

public sealed partial class ActionCompiler
{
    private static bool HasPlayerList(Bitmap bitmap)
    {
        double scale = Math.Min(bitmap.Width / 1920d, bitmap.Height / 1080d);
        var edges = new bool[812];
        for (int y = 181; y < 810; y++)
        {
            int hits = 0;
            for (int x = 35; x < 118; x += 4)
            {
                var a = bitmap.GetPixel((int)(x * scale), (int)(y * scale));
                var b = bitmap.GetPixel((int)(x * scale), (int)((y + 2) * scale));
                if (Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B))) > 38) hits++;
            }
            edges[y] = hits >= 14;
            if (!edges[y]) continue;
            for (int gap = 93; gap < 130 && y - 2 * gap > 182; gap++)
                if (edges[y - gap] && Enumerable.Range(y - 2 * gap - 2, 5).Any(i => edges[i])) return true;
        }
        return false;
    }

    private static bool HasCardMark(View v, Mat template, IEnumerable<int> slots, double top, double bottom)
    {
        if (v.Theme != ASPAssistant.Core.Models.GameShopTheme.Closure || template.Empty()) return false;
        using var image = Cv2.ImDecode(v.Frame.Image, ImreadModes.Grayscale);
        using var icon = template.Resize(new Size(), v.S * v.K, v.S * v.K);
        using var scores = new Mat();
        foreach (int slot in slots)
        {
            var card = ShopLayout.Card(slot, v.W, v.H, v.K, v.Theme);
            var box = Rect.FromLTRB((int)(card.Left + card.Width * .12), (int)(card.Top + card.Height * top),
                (int)(card.Right - card.Width * .12), (int)(card.Top + card.Height * bottom));
            box = box.Intersect(new Rect(0, 0, v.W, v.H));
            if (box.Width < icon.Width || box.Height < icon.Height) continue;
            using var crop = new Mat(image, box);
            Cv2.MatchTemplate(crop, icon, scores, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(scores, out _, out double best);
            if (best >= .87) return true;
        }
        return false;
    }

    private bool HasUntimedClock(View v)
    {
        using var image = Cv2.ImDecode(v.Frame.Image, ImreadModes.Grayscale);
        int right = (int)Math.Round(49 * v.S), left = (int)Math.Round(262 * v.S);
        using var screen = new Mat(image, new Rect(v.W - left, 0, left - right, (int)Math.Round(145 * v.S)));
        using var crop = screen.Resize(new Size(213, 145));
        using var scores = new Mat();
        foreach (var clock in _untimedClocks.Where(c => !c.Empty()))
        foreach (double scale in new[] { .9, 1, 1.1 })
        {
            using var icon = clock.Resize(new Size(), scale, scale);
            Cv2.MatchTemplate(crop, icon, scores, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(scores, out _, out double best);
            if (best >= .80) return true;
        }
        return false;
    }
}
