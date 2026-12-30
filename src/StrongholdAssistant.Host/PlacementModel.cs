using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace StrongholdAssistant.Host;

// 仅随带有本地模型的构建启用。由站位任务首次调用，不阻塞窗口初始化。
internal static class PlacementModel
{
    private const string Digest = "F97CEF538B69E0E194A7924EF482CF2C3EC282C14700EC036704024C09BFA82A";
    private const int Capacity = 64 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Version();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Init(byte[] path, int length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Run(byte[] request, int length, [Out] byte[] reply, int capacity);

#if SA_PLACEMENT
    private static readonly Lazy<Func<string, string?>?> Engine = new(() =>
        Load(Path.Combine(AppContext.BaseDirectory, "placement")));
    internal static Func<string, string?>? Predictor => Engine.Value;
#else
    internal static Func<string, string?>? Predictor => null;
#endif

    internal static Func<string, string?>? Load(string directory)
    {
        var model = Path.Combine(directory, "placement-v0.2.0.genrs");
        var library = Path.Combine(directory, "sa_placement.dll");
        try
        {
            using var file = File.OpenRead(model);
            if (file.Length != 9562883 || Convert.ToHexString(SHA256.HashData(file)) != Digest ||
                !NativeLibrary.TryLoad(library, out var handle)) return null;
            // 成功时库随进程存活，避免与尚在计算的旧局并发卸载。
            T Bind<T>(string name) where T : Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(handle, name));
            bool loaded = false;
            try
            {
                if (Bind<Version>("sa_placement_version")() != 1) return null;
                var run = Bind<Run>("sa_placement_run");
                var path = Utf8.GetBytes(model);
                if (Bind<Init>("sa_placement_init")(path, path.Length) != 0) return null;
                loaded = true;
                return request =>
                {
                    var input = Utf8.GetBytes(request);
                    var output = new byte[Capacity];
                    int count = run(input, input.Length, output, Capacity);
                    if (count is <= 0 or > Capacity) return null;
                    try { return Utf8.GetString(output, 0, count); }
                    catch (DecoderFallbackException) { return null; }
                };
            }
            finally { if (!loaded) NativeLibrary.Free(handle); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EntryPointNotFoundException
            or BadImageFormatException or DllNotFoundException) { return null; }
    }
}
