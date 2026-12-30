using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;
using ASPAssistant.Core.Interop;
using Microsoft.Web.WebView2.Core;

namespace StrongholdAssistant.Host;

internal enum BattleStage { Permission, Connection, Monitor, Stream, Decode, GameVersion }

public partial class MainWindow
{
    private IDisposable? SubscribeBattle(Action<ReplayFrame> publish)
    {
        if (!ProcessElevation.Current)
        {
            publish(new("denied") { FailureStage = BattleStage.Permission });
            return null;
        }
        return new LiveBattle(this, _api, publish, () =>
        {
            var window = _tracker.CurrentGameWindowHandle;
            if (window == 0 || _capture.Connection.State.Source != "pc") return 0;
            User32.GetWindowThreadProcessId(window, out uint pid);
            return pid;
        });
    }

#if DEBUG
    private LiveBattle? _testBattle;
    private IDisposable SubscribeFixture(Action<ReplayFrame> publish) =>
        _testBattle = new LiveBattle(this, _api, publish, null);

    internal Task CheckBattleAsync(byte[][]? packets) => _testBattle!.CheckAsync(packets);
#endif
}

// 单独的空白 WebView2 只执行程序集资源。与界面没有消息桥，不接收外部脚本或地址。
internal sealed class LiveBattle : IDisposable
{
    private readonly HostApi _api;
    private readonly Action<ReplayFrame> _publish;
    private readonly MainWindow _window;
    private readonly CancellationTokenSource _stop = new();
    private CoreWebView2Controller? _controller;
    private BattleMonitor? _monitor;

    public LiveBattle(MainWindow window, HostApi api, Action<ReplayFrame> publish, Func<uint>? game)
    {
        _window = window;
        _api = api;
        _publish = publish;
        if (game != null) _ = RunAsync(game, _stop.Token);
    }

    private async Task RunAsync(Func<uint> game, CancellationToken stop)
    {
        var stage = BattleStage.Connection;
        try
        {
            (uint Pid, BattleConnection? Connection) previous = default;
            while (!stop.IsCancellationRequested)
            {
                stage = BattleStage.Connection;
                uint pid = game();
                var current = pid == 0 ? null : await Task.Run(() => BattleConnection.Find(pid), stop);
                stop.ThrowIfCancellationRequested();
                if (pid != game()) continue;
                if (previous != (pid, current))
                {
                    _monitor?.Dispose();
                    _monitor = null;
                    if (previous.Connection != null) await ResetAsync("disconnected", BattleStage.Connection);
                    stop.ThrowIfCancellationRequested();
                    stage = BattleStage.Monitor;
                    if (current is { } connection) _monitor = new(connection);
                    previous = (pid, current);
                }
                if (_monitor != null)
                {
                    try
                    {
                        stage = BattleStage.Stream;
                        var batch = _monitor.Drain();
                        stage = BattleStage.Decode;
                        if (batch.Length > 0) await FeedAsync(batch);
                    }
                    catch (InvalidDataException) when (!stop.IsCancellationRequested)
                    {
                        _monitor.Dispose();
                        _monitor = null;
                        previous = default;
                        await ResetAsync("invalid", stage);
                    }
                }
                await Task.Delay(pid == 0 ? 500 : _monitor == null ? 60 : 100, stop);
            }
        }
        catch (Exception) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { _publish(Failure(ex, stage)); }
        finally { Dispose(); }
    }

    internal static ReplayFrame Failure(Exception error, BattleStage stage)
    {
        string status = error switch
        {
            UnauthorizedAccessException or System.ComponentModel.Win32Exception { NativeErrorCode: 5 }
                or COMException { HResult: unchecked((int)0x80070005) } => "denied",
            DllNotFoundException or EntryPointNotFoundException when stage == BattleStage.Monitor => "componentUnavailable",
            _ => "disconnected"
        };
        return new(status) { FailureStage = stage };
    }

    private async Task EnsureEngineAsync()
    {
        if (_controller != null) return;
        var environment = _window.Browser.CoreWebView2.Environment;
        var controller = await environment.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(_window).Handle);
        if (_stop.IsCancellationRequested) { controller.Close(); throw new OperationCanceledException(); }
        _controller = controller;
        controller.IsVisible = false;
        var web = controller.CoreWebView2;
        web.Settings.IsWebMessageEnabled = false;
        web.Settings.AreHostObjectsAllowed = false;
        web.Settings.AreDevToolsEnabled = false;
        web.NavigationStarting += (_, args) => args.Cancel = true;
        web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        web.WebResourceRequested += (_, e) => e.Response = environment.CreateWebResourceResponse(null, 403, "Offline", "");
        using var reader = new StreamReader(typeof(LiveBattle).Assembly.GetManifestResourceStream("Stronghold.Live.js")!);
        if (await web.ExecuteScriptAsync(reader.ReadToEnd()) != "true") throw new InvalidOperationException("内置解析器加载失败。");
    }

    private async Task FeedAsync(BattleFrame[] batch)
    {
        await EnsureEngineAsync();
        if (_stop.IsCancellationRequested) return;
        // JSON 只含白名单消息、数字和 Base64。空结果与脚本异常分开。
        var input = JsonSerializer.Serialize(batch);
        // 直接返回对象时 WebView2 会把毫秒整数改成科学计数法，破坏严格的 Int64 校验。
        string value = await _controller!.CoreWebView2.ExecuteScriptAsync($"JSON.stringify(globalThis.saLive({input}))");
        if (_stop.IsCancellationRequested) return;
        var json = JsonSerializer.Deserialize<string>(value) ?? throw new InvalidDataException();
        if (json == "null") return;
        var frame = _api.ReadLiveSnapshot(json);
        // 脚本报告异常后会拒收旧同步。串行清退后再收下一批，界面仍显示解析失败。
        if (frame.Status == "invalid") await ResetAsync("invalid", BattleStage.Decode);
        else _publish(frame);
    }

    private async Task ResetAsync(string status, BattleStage stage)
    {
        var cleared = new ReplayFrame(status);
        if (_controller != null)
        {
            // 立即推进宿主局号，避免清退与下一次同步之间仍能接收旧局回调。
            var json = await _controller.CoreWebView2.ExecuteScriptAsync($"globalThis.saLive(null,{JsonSerializer.Serialize(status)})");
            if (!_stop.IsCancellationRequested && json != "null" && _api.ReadLiveSnapshot(json) is { Status: "waiting" } frame)
                cleared = frame with { Status = status };
        }
        if (!_stop.IsCancellationRequested) _publish(cleared with { FailureStage = stage });
    }

#if DEBUG
    private BattleStream _testStream = new();
    internal async Task CheckAsync(byte[][]? packets)
    {
        if (_stop.IsCancellationRequested) throw new InvalidOperationException("已停止旁路。");
        if (packets == null || packets.Length == 0)
        {
            _testStream = new();
            if (packets == null) await ResetAsync("disconnected", BattleStage.Connection);
            else await ResetAsync("denied", BattleStage.Permission);
            return;
        }
        var game = new BattleConnection(0x0100000a, 52000, 0x0200000a, 6100);
        List<BattleFrame> frames = [];
        foreach (var packet in packets)
            game.Accept(packet, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), _testStream, frames);
        if (frames.Count > 0) await FeedAsync(frames.ToArray());
    }
#endif

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _monitor?.Dispose();
        _monitor = null;
        _controller?.Close();
        _controller = null;
        _stop.Dispose();
    }
}
