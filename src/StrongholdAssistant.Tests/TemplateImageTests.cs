using ASPAssistant.Core.Control;
using ASPAssistant.Core.Services;
using Moq;
using OpenCvSharp;

namespace StrongholdAssistant.Tests;

public class TemplateImageTests
{
    [Theory]
    [InlineData("assistant")]
    [InlineData("卫戍 助手🚀")]
    public void CompilerAndTemplatesLoadFromInstallDirectory(string name)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var data = Path.Combine(root.FullName, name, "data");
            string Template(string file) => Path.Combine(data, "control", file + ".png");
            Directory.CreateDirectory(Path.Combine(data, "control"));
            foreach (var file in new[] { "operators", "equipment", "strategies", "operator_profiles", "garrison_maps", "garrison_routes" })
                File.Copy(Path.Combine(AppContext.BaseDirectory, "data", file + ".json"), Path.Combine(data, file + ".json"));
            using var sample = new Mat(4, 6, MatType.CV_8UC4, new Scalar(90, 90, 90, 128));
            var png = sample.ImEncode(".png");
            foreach (var file in new[] { "shop-frozen-closure", "shop-empty-closure", "rest-untimed-closure", "rest-untimed-terminal", "rest-untimed-ursus" })
                File.WriteAllBytes(Template(file), png);

            using var compiler = new ActionCompiler(Mock.Of<IOcrEngine>(), data);
            using var gray = TemplateImage.Load(Template("shop-frozen-closure"), ImreadModes.Grayscale);
            Assert.Equal(1, gray.Channels());
            Assert.Equal(90, gray.At<byte>(1, 1));
            var item = Path.Combine(data, "装备.webp");
            File.WriteAllBytes(item, sample.ImEncode(".webp"));
            using var color = TemplateImage.Load(item, ImreadModes.Unchanged);
            Assert.Equal(4, color.Channels());
            Assert.Equal(128, color.At<Vec4b>(1, 1).Item3);
        }
        finally { root.Delete(true); }
    }
}
