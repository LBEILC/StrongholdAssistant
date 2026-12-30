using MaaFramework.Binding;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public sealed class RecognitionRuntimeTests
{
    [Fact]
    public void UnrelatedFailuresAreNotAttributedToMaa()
    {
        Assert.Null(RecognitionRuntime.Describe(new DllNotFoundException("Other.dll"), RecognitionRuntime.NativeDirectory));
        Assert.Null(RecognitionRuntime.Describe(new FileNotFoundException(), RecognitionRuntime.NativeDirectory));
    }

    [Theory]
    [InlineData("MaaFramework.dll")]
    [InlineData("opencv_world4_maa.dll")]
    [InlineData("MaaToolkit.dll")]
    public void MissingComponentNamesTheAbsentFile(string missing)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var name in new[] { "MaaFramework.dll", "MaaUtils.dll", "fastdeploy_ppocr_maa.dll",
                         "onnxruntime_maa.dll", "opencv_world4_maa.dll", "MaaToolkit.dll" }.Except([missing]))
                File.WriteAllBytes(Path.Combine(directory.FullName, name), []);

            var error = new DllNotFoundException("Unable to load DLL 'MaaToolkit' (0x8007007E)");
            var message = RecognitionRuntime.Describe(error, directory.FullName);
            Assert.Contains("0x8007007E", message);
            Assert.Contains($"找不到 {missing}", message);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task LoadingFailureRetainsOriginalCodeAndLeavesOtherCommandsAvailable()
    {
        var api = await HostApi.CreateAsync(Path.Combine(AppContext.BaseDirectory, "data"),
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var error = new TypeInitializationException("OCR",
            new DllNotFoundException("Unable to load DLL 'MaaFramework' (0x8007045A)"));
        api.RecognitionError = RecognitionRuntime.Describe(error, RecognitionRuntime.NativeDirectory);
        Assert.Contains("0x8007045A", api.RecognitionError);
        Assert.Contains("初始化失败", api.RecognitionError);
        Assert.DoesNotContain("找不到", api.RecognitionError);
        foreach (var command in new[] { "rescan", "recognizeField", "startRosterScan" })
        {
            var failure = await Assert.ThrowsAsync<RecognitionException>(() => api.InvokeAsync(command, []));
            Assert.Equal(api.RecognitionError, failure.Message);
        }
        Assert.Same(api.Match, await api.InvokeAsync("match", []));
        var unavailable = await Assert.ThrowsAsync<LocalApiError>(() => api.RouteLocalAsync("GET",
            new Uri("http://localhost/v1/page"), [], default, (_, _, _) => throw new InvalidOperationException()));
        Assert.Equal(503, unavailable.Status);
        Assert.Equal(api.RecognitionError, unavailable.Message);
        var controller = RecognitionRuntime.Describe(new MaaJobStatusException("NullController"),
            RecognitionRuntime.NativeDirectory);
        Assert.Contains("已存在", controller);
        Assert.DoesNotContain("隔离", controller);
    }
}
