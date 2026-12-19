#if ENABLE_BOSS_METER
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace StrongholdAssistant.Host;

// 仅在 WPF 调度线程使用。状态不写入配置，不经过本地 HTTP API。
internal sealed class BossMeter
{
    private sealed record OperatorRow(int Seat, string Name, long Damage);
    private sealed record Round(int Number, long?[] Seats, OperatorRow[] Operators, long? Dealt, long? Hp,
        bool Inferred, bool Settled, bool Ended);
    private sealed record Report(string Status, Round[]? Rounds, int Current, int? Match, bool Partial);

    private Process? _worker;
    private object _state = Idle("off");
    private static object Idle(string status) => new { status, running = false, rounds = Array.Empty<Round>() };

    public object Request(string? action, Window owner)
    {
        owner.Dispatcher.VerifyAccess();
        if (action == "stop") Stop();
        if (action != "start" || _worker != null) return _state;
        // 不将宿主的管理员权限传给单独放置的可选组件。
        if (ProcessElevation.Current) return _state = Idle("elevated");

        var directory = Path.Combine(AppContext.BaseDirectory, "BossMeter");
        var helper = Path.Combine(directory, "BossMeter.exe");
        if (!File.Exists(helper)) return _state = Idle("missing");
        if (!File.Exists(Path.Combine(Environment.SystemDirectory, "Npcap", "wpcap.dll")))
            return _state = Idle("driver");

        const string message = "只在本次运行中开启。通过已安装的 Npcap 只读统计本机明日方舟 PC 端的卫戍协议首领战。"
            + "切换页签后仍会继续，点击停止或退出助手即结束。\n\n不保存原始数据，不上传。仅显示同步中可见的伤害，数据可能不完整。确认开启？";
        if (MessageBox.Show(owner, message, "本机实战伤害", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes || !owner.IsLoaded)
            return _state = Idle("off");

        var info = new ProcessStartInfo(helper, "--local-pc")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        try
        {
            _worker = Process.Start(info);
            if (_worker == null) return _state = Idle("failed");
            // 管道保持打开，宿主异常退出时子进程从 EOF 获知应停止。
            _worker.BeginErrorReadLine();
            _worker.StandardInput.Write("LOCAL-PC-ONCE\n");
            _worker.StandardInput.Flush();
            _state = new { status = "starting", running = true, rounds = Array.Empty<Round>() };
            _ = ReadReportsAsync(_worker);
            return _state;
        }
        catch
        {
            Stop();
            return _state = Idle("failed");
        }
    }

    private async Task ReadReportsAsync(Process worker)
    {
        var final = "failed";
        try
        {
            while (await worker.StandardOutput.ReadLineAsync() is { } line)
            {
                if (worker != _worker || line.Length > 131072) return;
                var data = JsonSerializer.Deserialize<Report>(line, HostApi.JsonOptions);
                if (data == null) return;
                if (data.Status is "driver" or "incompatible")
                {
                    final = data.Status;
                    return;
                }
                _state = new
                {
                    data.Status, running = true, data.Current, data.Match, data.Partial,
                    rounds = data.Rounds ?? Array.Empty<Round>()
                };
            }
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException)
        {
            // 管道已关闭或报告格式不兼容，不把原始内容写入日志。
        }
        finally
        {
            if (worker == _worker)
            {
                Stop();
                _state = Idle(final);
            }
        }
    }

    public void Stop()
    {
        _state = Idle("off");
        using var worker = _worker;
        _worker = null;
        if (worker == null) return;
        try { worker.StandardInput.Close(); } catch (IOException) { }
        try
        {
            if (!worker.WaitForExit(600)) worker.Kill();
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
#endif
