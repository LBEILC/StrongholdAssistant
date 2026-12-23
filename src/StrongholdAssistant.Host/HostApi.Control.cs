using ASPAssistant.Core.Control;
using ASPAssistant.Core.Interop;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Services;

namespace StrongholdAssistant.Host;

public sealed record ControlSettings(bool Enabled = false, int Consent = 0, bool External = false,
    string Mode = "dryRun", string StopHotkey = "Ctrl+Alt+Q", bool Api = false)
{
    // TODO(design): 风险页上线时与界面的首版说明版本对齐。
    public const int ConsentVersion = 1;
    public ControlSettings Local()
    {
        bool enabled = Enabled && Consent == ConsentVersion;
        return this with { Enabled = enabled, External = enabled && External };
    }
}

public sealed partial class HostApi
{
    private ControlRunner? _control;
    private ScreenCaptureService? _controlCapture;
    private OcrScannerService? _controlScanner;
    private GameConnectionState? _controlTarget;
    private EmulatorDevice? _controlDevice;
    internal string ControlDirectory => Path.Combine(DataDirectory, "control");

    internal static bool ControlTargetChanged(GameConnectionState target, EmulatorDevice? device,
        GameConnectionState current, EmulatorDevice? connected) =>
        current.Problem != null || target.Source != current.Source ||
        (target.Source == "pc" ? target.Window != current.Window :
            device?.SameInputTarget(connected) != true || target.Width != current.Width || target.Height != current.Height);

    internal void InitializeControl(ScreenCaptureService capture, OcrScannerService scanner, IOcrEngine ocr, string data)
    {
        _controlCapture = capture;
        _controlScanner = scanner;
        SetControlCompiler(new ActionCompiler(ocr, data), ControlPreview.Render);
        capture.Connection.Changed += state =>
        {
            if (_controlTarget is { } target && ControlTargetChanged(target, _controlDevice, state, capture.Connection.ConnectedDevice))
                StopControl("lost");
        };
    }

    internal ControlRunner SetControlCompiler(IActionCompiler compiler, Func<ControlFrame, CompiledAction, byte[]> preview)
    {
        _control = new(ControlDirectory, compiler, preview);
        _control.Changed += RecordControlJob;
        _control.Changed += job => Changed?.Invoke("controlJob", job);
        return _control;
    }

    internal ControlJob RunActions(GameAction[] actions, string? mode, string source = "ui")
    {
        if (!ScreenshotsAllowed) throw new InvalidOperationException(ScreenshotRequired);
        var settings = Settings.Control;
        if (!settings.Enabled) throw new InvalidOperationException("先在设置里打开自动操作");
        if (source == "api" && !settings.External) throw new InvalidOperationException("外部操作已关闭。");
        if (_control?.Current?.State is "running" or "waitingConfirm") throw new InvalidOperationException("上一批操作还没做完");
        if (Connection.State != "connected" || _controlCapture is null) throw new InvalidOperationException("还没连上游戏");
        var connection = _controlCapture.Connection;
        var target = connection.State;
        var device = connection.ConnectedDevice;
        var pc = target.Source == "pc";
        if (pc && ProcessElevation.ForWindow(target.Window) && !ProcessElevation.Current)
            throw new InvalidOperationException("游戏是以管理员身份运行的，助手也要以管理员身份运行才能执行操作。");
        if (_control is null) throw new InvalidOperationException("动作编译器尚未就绪。");

        var pcSize = pc ? User32.GetClientRectScreen(target.Window) : null;
        void CheckTarget()
        {
            var now = connection.State;
            if (pc && User32.IsIconic(target.Window))
                throw new ControlLostException("游戏窗口已最小化。");
            if (ControlTargetChanged(target, device, now, connection.ConnectedDevice) ||
                pc && (!User32.IsWindow(target.Window) || User32.GetClientRectScreen(target.Window) is not { } rect ||
                    rect.Width != pcSize?.Width || rect.Height != pcSize?.Height))
                throw new ControlLostException("游戏连接已变化。");
        }
        async Task<ControlFrame> Capture(GameAction action, CancellationToken token)
        {
            CheckTarget();
            token.ThrowIfCancellationRequested();
            byte[]? bytes = null;
            var capturedAt = DateTimeOffset.UtcNow;
            Task<byte[]?> Read()
            {
                capturedAt = DateTimeOffset.UtcNow;
                bytes = pc ? _controlCapture.CaptureWindowScreen() : connection.CaptureAdbScreen(int.MaxValue);
                if (bytes == null) throw new ControlLostException("游戏截图失败。");
                return Task.FromResult<byte[]?>(bytes);
            }
            FieldState? field = null;
            int? benchFree = null;
            if (action is BuyAction or SellAction or MoveAction or FaceAction)
            {
                try
                {
                    field = await _controlScanner!.ReadCurrentFieldAsync(Read, async (frame, at, economy, main, visible, shop) =>
                    {
                        var current = await RecognizeFieldFrameAsync(frame, at, economy, main, visible, shop);
                        lock (_fieldGate)
                            if (_restCells?.At == at)
                            {
                                var occupied = current.Units.Select(u => u.Cell).ToHashSet();
                                foreach (var s in current.Summons ?? []) occupied.Add(new(s.Zone, s.Col, s.Row));
                                benchFree = BenchFree(_restCells.Cells, occupied);
                            }
                        return current;
                    });
                }
                // 购买后可能停在卡片详情；保留该帧，供核对器判定是否可以收起。
                catch (FieldDetailException) when (action is BuyAction && bytes != null) { }
                catch (Exception e) when (e is RecognitionException or InvalidOperationException)
                { throw new ControlScreenException(e.Message); }
            }
            else await Read();
            // 第一次下发时可能还没有场上快照，用首次动作前识别补齐基线。
            lock (_fieldGate)
                if (_beforeActions == null && field != null) _beforeActions = field;
            CheckTarget();
            token.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(bytes!);
            using var image = System.Drawing.Image.FromStream(stream);
            var state = GetMatchState();
            if (action is not (StartSoloAction or LeaveResultAction) &&
                state.ModeId.Value?.StartsWith("mode_single_", StringComparison.Ordinal) != true)
                throw new ControlScreenException("尚未确认单人规程，禁止下发操作。");
            lock (_historyGate)
                return new(bytes!, image.Width, image.Height, field, state, pc) { CapturedAt = capturedAt,
                    PlayerFeedback = source == "api", BenchFree = benchFree,
                    MatchId = _activeRecord, ConfirmedOpening = _activeRecord != null && _activeRecord == _confirmedOpeningRecord };
        }

        _controlTarget = target;
        _controlDevice = device;
        return _control.Start(source, mode ?? settings.Mode, settings.Mode, actions, Capture, () =>
        {
            CheckTarget();
            return pc ? new PcGameInput(target.Window, pcSize?.Width, pcSize?.Height) : connection.CreateControlInput(device!, target);
        }, CheckTarget);
    }

    internal void ObserveStopHotkey(uint key, bool down, uint modifiers, bool device)
    {
        if (!device || !down || HotkeyParser.Parse(Settings.Control.StopHotkey) is not { } stop) return;
        uint normalized = key switch { 0xA0 or 0xA1 => 0x10, 0xA2 or 0xA3 => 0x11, 0xA4 or 0xA5 => 0x12, _ => key };
        if (stop.Key == normalized && (modifiers & stop.Modifiers) == stop.Modifiers) StopControl("hotkey");
    }

    internal void StopControl(string reason) => _control?.Stop(reason);
    internal Task StopControlAsync()
    {
        StopControl("user");
        return _control?.Completion ?? Task.CompletedTask;
    }

    internal void ObserveControlInput()
    {
        if (Settings.Control.Enabled && _controlTarget is { Source: "pc" } target && _controlCapture?.Connection.State.Window == target.Window)
            _control?.ObservePlayer(User32.GetForegroundWindow() == target.Window);
    }
}
