using System.Text.RegularExpressions;
using MaaFramework.Binding;

namespace StrongholdAssistant.Host;

internal static class RecognitionRuntime
{
    internal static readonly string NativeDirectory =
        Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native");

    // 按随包 x64 版 MaaFramework 的导入表检查，排除不参与 OCR 加载的插件。
    private static readonly string[] FrameworkFiles =
        ["MaaFramework.dll", "MaaUtils.dll", "fastdeploy_ppocr_maa.dll", "onnxruntime_maa.dll", "opencv_world4_maa.dll"];

    internal static string? Describe(Exception exception, string directory)
    {
        var error = exception.GetBaseException();
        const string prefix = "识别功能用不了：";
        if (error is MaaJobStatusException && error.Message.Contains("NullController"))
        {
            const string controller = "MaaCustomControlUnit.dll";
            return File.Exists(Path.Combine(directory, controller))
                ? $"{prefix}{controller} 已存在，但控制器初始化失败（NullController）。请重启助手，仍失败时导出诊断包。"
                : $"{prefix}在 app/runtimes/win-x64/native 找不到 {controller}。请检查安全软件隔离记录，重新安装助手或完整解压压缩包。";
        }
        if (error is not (DllNotFoundException or BadImageFormatException or EntryPointNotFoundException))
            return null;
        var toolkit = error.Message.Contains("MaaToolkit");
        if (!toolkit && !error.Message.Contains("MaaFramework")) return null;

        // DllNotFoundException.HResult 是托管异常代码，加载器的原始错误码在消息里。
        var code = Regex.Match(error.Message, @"0x[0-9a-fA-F]{8}").Value;
        var reason = code.Length > 0 ? code : error.GetType().Name;
        var component = toolkit ? "MaaToolkit.dll" : "MaaFramework.dll";
        var files = toolkit ? FrameworkFiles.Prepend(component) : FrameworkFiles;
        var missing = files.FirstOrDefault(file => !File.Exists(Path.Combine(directory, file)));
        if (missing is not null)
            return $"{prefix}{component} 加载失败（{reason}）。在 app/runtimes/win-x64/native 找不到 {missing}，请检查隔离记录并重新解压完整压缩包。";

        var stage = code == "0x8007045A" ? "初始化失败" : "加载失败";
        return $"{prefix}{component} {stage}（{reason}）。已找到组件文件。请将完整压缩包解压到新目录，若仍失败，请用微软 Visual C++ 运行库（x64）安装程序修复。";
    }
}
