using OpenCvSharp;

namespace ASPAssistant.Core.Services;

internal static class TemplateImage
{
    // 路径只交给 .NET，避免 OpenCV 在 Windows 上把文件名转成 ANSI。
    internal static Mat Load(string path, ImreadModes mode)
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        // 沿用 ImRead 对不可读模板返回空图的行为。
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new Mat(); }
        return bytes.Length == 0 ? new Mat() : Cv2.ImDecode(bytes, mode);
    }
}
