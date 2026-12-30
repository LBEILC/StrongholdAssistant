using ASPAssistant.Core.Control;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Services;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public sealed class ControlRunnerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private readonly Compiler _compiler = new();
    private readonly Input _input = new();
    private readonly ControlRunner _runner;
    private readonly byte[][] _images = new[] { "collection-money-one.png", "collection-money-zero.png" }
        .Select(name => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", name))).ToArray();
    private int _captures;
    public ControlRunnerTests() => _runner = new(_root, _compiler, (frame, _) => frame.Image);
    private ControlJob Start(string mode, int count = 2, string? ceiling = null) => _runner.Start("ui", mode, ceiling ?? mode,
        Enumerable.Repeat<GameAction>(new RefreshAction(), count).ToArray(), (_, _) =>
        {
            var bytes = _images[_captures++ % _images.Length];
            using var stream = new MemoryStream(bytes);
            using var image = System.Drawing.Image.FromStream(stream);
            return Task.FromResult(new ControlFrame(bytes, image.Width, image.Height, null, null, false));
        }, () => _input);

    [Theory]
    [InlineData("auto", "dryRun", 0)]
    [InlineData("dryRun", "auto", 0)]
    [InlineData("auto", "auto", 2)]
    public async Task ModeAndPreviews(string requested, string ceiling, int expected)
    {
        Start(requested, ceiling: ceiling);
        await _runner.Completion;
        var job = _runner.Current!;
        Assert.Equal("done", job.State);
        Assert.Equal(expected, _input.Count);
        Assert.All(job.Steps, step =>
        {
            Assert.Equal("done", step.State);
            var uri = new Uri(step.Preview!);
            Assert.Equal("control.local", uri.Host);
            Assert.True(File.Exists(Path.Combine(_root, uri.AbsolutePath.TrimStart('/'))));
        });
        if (expected > 1) Assert.True((_input.Times[1] - _input.Times[0]).TotalMilliseconds >= 250);
    }

    [Fact]
    public async Task ConfirmWaitsAndSkips()
    {
        var waits = System.Threading.Channels.Channel.CreateUnbounded<ControlJob>();
        _runner.Changed += j => { if (j.State == "waitingConfirm") waits.Writer.TryWrite(j); };
        Start("auto", ceiling: "confirm");
        var first = await waits.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, _input.Count);
        _runner.Confirm(first.Id, "skip");
        var second = await waits.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, _input.Count);
        _runner.Confirm(second.Id, "run");
        await _runner.Completion;
        Assert.Equal(1, _input.Count);
        Assert.Equal(new[] { "skipped", "done" }, _runner.Current!.Steps.Select(s => s.State));
    }

    [Theory]
    [InlineData("mismatch", 0)]
    [InlineData("verify", 2)]
    public async Task FailureCancelsRemaining(string reason, int checks)
    {
        _compiler.Failure = reason;
        Start("auto");
        await _runner.Completion;
        var job = _runner.Current!;
        Assert.Equal("failed", job.State);
        Assert.Equal(reason, job.Reason);
        Assert.Equal(checks, _compiler.Checks);
        Assert.Equal(new[] { "failed", "cancelled" }, job.Steps.Select(s => s.State));
    }

    [Theory]
    [InlineData("hotkey")]
    [InlineData("user")]
    public async Task StopReleasesDrag(string reason)
    {
        _compiler.Step = new DragStep(0, 0, 1, 1, 20_000, 100, 50);
        Start("auto");
        await _input.Down.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _runner.Stop(reason);
        await _runner.Completion;
        Assert.Equal("UP", _input.Commands.Last()[7]);
        Assert.Equal(reason, _runner.Current!.Reason);
        Assert.Equal(1, _input.Count);
        Assert.All(_runner.Current.Steps, s => Assert.Equal("cancelled", s.State));
    }

    [Theory]
    [InlineData("Ctrl+Alt+Q", 0x51u, true, 3u, true, true)]
    [InlineData("Ctrl+Alt+Q", 0x51u, true, 7u, true, true)]
    [InlineData("Ctrl+Alt+Q", 0x51u, true, 2u, true, false)]
    [InlineData("Ctrl+Alt+Q", 0x52u, true, 3u, true, false)]
    [InlineData("Ctrl+Alt+Q", 0x51u, false, 3u, true, false)]
    [InlineData("Ctrl+Alt+Q", 0x51u, true, 3u, false, false)]
    [InlineData("", 0x51u, true, 3u, true, false)]
    [InlineData("Shift+F2", 0x51u, true, 3u, true, false)]
    [InlineData("Shift+F2", 0x71u, true, 4u, true, true)]
    [InlineData("Ctrl", 0xA3u, true, 2u, true, true)]
    public async Task StopHotkeyDuringDrag(string combo, uint key, bool down, uint modifiers, bool device, bool matches)
    {
        Directory.CreateDirectory(_root);
        var api = await HostApi.CreateAsync(Path.Combine(AppContext.BaseDirectory, "data"), _root);
        api.SaveSettings(api.Settings with { Control = new(true, ControlSettings.ConsentVersion, StopHotkey: combo) });
        var runner = api.SetControlCompiler(_compiler, (f, _) => f.Image);
        _compiler.Step = new DragStep(0, 0, 1, 1, Timeout.Infinite, 100, 50);
        runner.Start("ui", "auto", "auto", [new RefreshAction(), new RefreshAction()],
            (_, _) => Task.FromResult(new ControlFrame(_images[0], 1920, 1080, null, null, false)), () => _input);
        await _input.Down.Task.WaitAsync(TimeSpan.FromSeconds(5));

        api.ObserveStopHotkey(key, down, modifiers, device);
        // 未匹配时手动结束拖动。首次停因不会被覆盖，误触发会留下 hotkey。
        if (!matches) api.StopControl("user");
        await runner.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(matches ? "hotkey" : "user", runner.Current!.Reason);
        Assert.Equal(matches, runner.Paused);
        Assert.Equal("stopped", runner.Current.State);
        Assert.Equal(new[] { "cancelled", "cancelled" }, runner.Current.Steps.Select(s => s.State));
        Assert.Equal(1, _input.Count);
        Assert.Equal(new[] { "DOWN", "UP" }, _input.Commands.Select(c => c[7]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HttpAndCliStopTheActiveDrag(bool cli)
    {
        Directory.CreateDirectory(_root);
        var api = await HostApi.CreateAsync(Path.Combine(AppContext.BaseDirectory, "data"), _root);
        var runner = api.SetControlCompiler(_compiler, (f, _) => f.Image);
        using var server = new LocalHttpServer(_root, "default", (m, u, b, t) => api.RouteLocalAsync(m, u, b, t,
            (_, _, _) => throw new InvalidOperationException()));
        _compiler.Step = new DragStep(0, 0, 1, 1, 8000, 100, 50);
        runner.Start("api", "auto", "auto", [new RefreshAction(), new RefreshAction()],
            (_, _) => Task.FromResult(new ControlFrame(_images[0], 1920, 1080, null, null, false)), () => _input);
        await _input.Down.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (cli)
        {
            int code = await StrongholdAssistant.Cli.Program.RunAsync(["stop"], _root, TextWriter.Null, TextWriter.Null);
            Assert.Equal(0, code);
        }
        else
        {
            using var descriptor = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "api.json")));
            using var client = new HttpClient { BaseAddress = new Uri(server.Address) };
            client.DefaultRequestHeaders.Authorization = new("Bearer", descriptor.RootElement.GetProperty("token").GetString());
            using var response = await client.PostAsync("/v1/stop", null);
            response.EnsureSuccessStatusCode();
        }
        await runner.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("api", runner.Current!.Reason);
        Assert.Equal(1, _input.Count);
        Assert.Equal("UP", _input.Commands.Last()[7]);
    }

    [Fact]
    public async Task AbandonedHttpWaitReleasesDrag()
    {
        Directory.CreateDirectory(_root);
        var api = await HostApi.CreateAsync(Path.Combine(AppContext.BaseDirectory, "data"), _root);
        var runner = api.SetControlCompiler(_compiler, (f, _) => f.Image);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new LocalHttpServer(_root, "default", (m, u, b, t) =>
        {
            var result = api.RouteLocalAsync(m, u, b, t, (_, _, _) => throw new InvalidOperationException());
            waiting.TrySetResult();
            return result;
        });
        _compiler.Step = new DragStep(0, 0, 1, 1, 8000, 100, 50);
        var job = runner.Start("api", "auto", "auto", [new RefreshAction(), new RefreshAction()], (_, _) =>
            Task.FromResult(new ControlFrame(_images[0], 1920, 1080, null, null, false)), () => _input);
        await _input.Down.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using (var client = new System.Net.Sockets.TcpClient())
        {
            await client.ConnectAsync("127.0.0.1", new Uri(server.Address).Port);
            using var descriptor = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "api.json")));
            var key = descriptor.RootElement.GetProperty("token").GetString();
            var request = $"GET /v1/jobs/{job.Id}?wait=60 HTTP/1.1\r\nHost: localhost\r\nAuthorization: Bearer {key}\r\n\r\n";
            await client.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes(request));
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        await runner.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("timeout", runner.Current!.Reason);
        Assert.Equal(1, _input.Count);
        Assert.Equal("UP", _input.Commands.Last()[7]);
    }

    [Fact]
    public async Task PlayerTakesOverUntilExplicitResume()
    {
        _compiler.Step = new DragStep(0, 0, 1, 1, 20_000, 100, 50);
        Start("auto");
        await _input.Down.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _runner.ObservePlayer(true);
        await _runner.Completion;
        Assert.Equal("input", _runner.Current!.Reason);
        Assert.Throws<InvalidOperationException>(() => Start("auto"));
        Assert.True(new ControlRunner(_root, _compiler, (f, _) => f.Image).Paused);
        _runner.Resume();
        Assert.False(new ControlRunner(_root, _compiler, (f, _) => f.Image).Paused);
        _compiler.Step = new TapStep(.5, .5);
        Start("auto", 1);
        await _runner.Completion;
        Assert.Equal("done", _runner.Current.State);
    }

    [Fact]
    public void MatchLimitSurvivesRoundChangesUntilNewMatch()
    {
        var budget = new ControlBudget(_root);
        for (int n = 0; n < ControlBudget.MatchLimit; n++)
            Assert.Null(budget.Reserve("first", 1 + n / ControlBudget.RoundLimit));
        Assert.Contains("本局", budget.Reserve("first", 7));
        Assert.Contains("本局", budget.Reserve(null, 1));
        Assert.Contains("本局", new ControlBudget(_root).Reserve("restarted", 8));
        Assert.Contains("本局", budget.Reserve("changed-history-id", 1));
        Assert.Null(budget.Reserve("next", 1, confirmedOpening: true));
    }

    [Fact]
    public void RestartMidMatchKeepsRoundCountUntilConfirmedOpening()
    {
        var budget = new ControlBudget(_root);
        for (int n = 0; n < ControlBudget.RoundLimit; n++) Assert.Null(budget.Reserve("old-id", 2));
        Assert.Contains("休整期", new ControlBudget(_root).Reserve("new-runtime-id", 2));
        Assert.Null(new ControlBudget(_root).Reserve("observed-opening", 1, confirmedOpening: true));
    }

    [Fact]
    public async Task ReadyConfirmationKeepsRoundWhenDialogCoversIdentifiers()
    {
        async Task Check(int? nextRound, string expected)
        {
            int captures = 0;
            var runner = new ControlRunner(_root, new ReadyCompiler(), (frame, _) => frame.Image);
            runner.Start("ui", "auto", "auto", [new ReadyAction()], (_, _) =>
            {
                bool first = captures++ == 0;
                var state = new MatchState { Round = MatchFact<int?>.Of(first ? 14 : nextRound) };
                return Task.FromResult(new ControlFrame(_images[0], 1920, 1080, null, state, false)
                    { MatchId = first ? "sample" : null });
            }, () => _input);
            await runner.Completion;
            Assert.Equal(expected, runner.Current!.State);
        }
        await Check(null, "done");
        await Check(15, "failed");
    }

    private sealed class ReadyCompiler : IActionCompiler
    {
        public CompileResult Compile(GameAction action, ControlFrame now) =>
            new(new(action, "就绪", [new TapStep(.5,.5)], 0) { Continue = now.MatchId != null }, null, null);
        public VerifyResult Verify(GameAction action, ControlFrame before, ControlFrame after) => new(true, null);
    }

    [Fact]
    public async Task TooLittleTimeForPurchaseSendsNothing()
    {
        _compiler.Expires = DateTimeOffset.UtcNow.AddSeconds(1);
        _runner.Start("api", "auto", "auto", [new BuyAction(0), new RefreshAction()], (_, _) =>
            Task.FromResult(new ControlFrame(_images[0], 1920, 1080, null, null, false)), () => _input);
        await _runner.Completion;
        Assert.Equal("timeout", _runner.Current!.Reason);
        Assert.Equal(0, _input.Count);
    }

    [Fact]
    public async Task UnattendedClientTimesOutWhileWaitingForConfirmation()
    {
        var runner = new ControlRunner(_root, _compiler, (f, _) => f.Image) { ClientTimeout = TimeSpan.FromMilliseconds(150) };
        runner.Start("api", "confirm", "auto", [new BuyAction(0)], (_, _) =>
            Task.FromResult(new ControlFrame(_images[0], 1920, 1080, null, null, false)), () => _input);
        await runner.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("timeout", runner.Current!.Reason);
        Assert.Equal(0, _input.Count);
    }

    [Fact]
    public async Task TargetLostDuringDragReleasesAndCancelsNextAction()
    {
        _compiler.Step = new DragStep(0, 0, 1, 1, 20_000, 100, 50);
        _runner.Start("ui", "auto", "auto", [new MoveAction(new("bench", 1, 0), new("board", 1, 0)), new RefreshAction()],
            (_, _) => Task.FromResult(new ControlFrame(_images[0], 1920, 1080, null, null, false)), () => _input,
            () => { if (_input.Down.Task.IsCompleted) throw new ControlLostException("窗口尺寸已变化"); });
        await _runner.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("lost", _runner.Current!.Reason);
        Assert.Equal(1, _input.Count);
        Assert.Equal("UP", _input.Commands.Last()[7]);
        Assert.Throws<InvalidOperationException>(() => Start("auto"));
        _runner.Resume();
        Assert.False(_runner.Paused);
    }

    [Fact]
    public async Task AuditContainsActionSourceAndResultWithoutCallerText()
    {
        _runner.Start("api", "dryRun", "auto", [new BuyAction(0, "private-key")],
            (_, _) => Task.FromResult(new ControlFrame(_images[0], 1920, 1080, null, null, false)), () => _input);
        await _runner.Completion;
        var job = _runner.Current!;
        var line = ControlRunner.AuditLine(job, 0, Assert.Single(job.Steps));
        Assert.Contains("api dryRun #1 BuyAction done", line);
        Assert.DoesNotContain("private-key", line);
    }

    [Fact]
    public async Task LimitSpansBatches()
    {
        Start("dryRun", 60);
        await _runner.Completion;
        Start("auto", 1);
        await _runner.Completion;
        Assert.Equal("limit", _runner.Current!.Reason);
        Assert.Equal(0, _input.Count);
    }

    [Fact]
    public void AdbTargetFollowsAndroidDisplayIndependentlyOfDesktopWindow()
    {
        var device = new EmulatorDevice("MuMu", "adb", "test", "{}") { DisplayId = 0 };
        var bound = new GameConnectionState("mumu", (nint)10, null, 1920, 1080);
        var hidden = bound with { Window = 0 };
        Assert.False(HostApi.ControlTargetChanged(bound, device, hidden, device with { Window = 0 }));
        Assert.True(HostApi.ControlTargetChanged(bound, device, hidden, null));
        Assert.True(HostApi.ControlTargetChanged(bound, device, hidden, device with { Serial = "another" }));
        Assert.True(HostApi.ControlTargetChanged(bound, device, hidden with { Width = 1280 }, device));
        Assert.True(HostApi.ControlTargetChanged(bound with { Source = "pc" }, null, hidden with { Source = "pc" }, null));
    }

    [Fact]
    public async Task InterruptedAdbDragCancelsOnlyOnOriginalDisplay()
    {
        List<string[]> sent = [];
        bool offline = true;
        using var connection = new GameConnectionService((_, args, _) =>
        {
            sent.Add(args);
            if (offline && args[7] != "DOWN") throw new ControlLostException("设备已断开");
        });
        var target = new EmulatorDevice("MuMu", "adb", "test", "{}") { DisplayId = 3 };
        var screen = new GameConnectionState("mumu", Width: 800, Height: 600);
        var input = connection.CreateControlInput(target, screen);
        await Assert.ThrowsAsync<ControlLostException>(() =>
            input.RunAsync(new DragStep(.1, .2, .8, .8, 1, 2, 1), default));
        offline = false;
        connection.CreateControlInput(target with { DisplayId = 0 }, screen);
        connection.CreateControlInput(target with { Serial = "other" }, screen);
        Assert.Equal(new[] { "DOWN", "MOVE", "CANCEL" }, sent.Select(a => a[7]));
        connection.CreateControlInput(target, screen);
        connection.CreateControlInput(target, screen);
        Assert.Equal("CANCEL", Assert.Single(sent.Skip(3))[7]);
        Assert.Equal(sent[2][8..], sent[3][8..]);
    }

    [Fact]
    public async Task AdbUsesBoundDisplayAndDragPhases()
    {
        List<string[]> commands = [];
        var adb = new AdbGameInput("test-device", 3, 800, 600, commands.Add);
        await adb.RunAsync(new TapStep(.5, .25), default);
        Assert.Equal(new[] { "-s", "test-device", "shell", "input", "-d", "3", "tap", "400", "150" }, commands[0]);
        await adb.RunAsync(new DragStep(.1, .2, 1, 1, 1, 2, 1), default);
        Assert.Equal(new[] { "DOWN", "80", "120" }, commands[1][7..]);
        Assert.Equal(new[] { "MOVE", "799", "599" }, commands[^2][7..]);
        Assert.Equal(new[] { "UP", "799", "599" }, commands[^1][7..]);
    }

    [Fact]
    public void OldSettingsGetLocalDefaults()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "settings.json");
        File.WriteAllText(path, "{}");
        var store = new HostSettingsStore(path);
        var settings = store.LoadSettings();
        Assert.Equal(new ControlSettings(false, 0, false, "dryRun", "Ctrl+Alt+Q", false), settings.Control);
        var enabled = new ControlSettings(true, 1, true, "confirm", "Alt+Q", true);
        store.SaveSettings(settings with { Control = enabled });
        Assert.Equal(enabled, store.LoadSettings().Control);
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    private sealed class Compiler : IActionCompiler
    {
        public string? Failure;
        public int Checks;
        public DateTimeOffset? Expires;
        public InputStep Step = new TapStep(.5, .5);
        public CompileResult Compile(GameAction action, ControlFrame now) => Failure == "mismatch"
            ? new(null, Failure, "目标变化") : new(new CompiledAction(action, action.GetType().Name, action is BuyAction ? [Step, Step] : [Step], 0) { RestEndsAt = Expires }, null, null);
        public VerifyResult Verify(GameAction action, ControlFrame before, ControlFrame after)
        { Checks++; return new(Failure != "verify", null); }
    }

    private sealed class Input : IGameInput
    {
        public int Count;
        public List<DateTimeOffset> Times = [];
        public List<string[]> Commands = [];
        public TaskCompletionSource Down = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task RunAsync(InputStep step, CancellationToken token)
        {
            Count++;
            Times.Add(DateTimeOffset.UtcNow);
            return new AdbGameInput("test", 3, 800, 600, args =>
            {
                Commands.Add(args);
                if (args.Contains("DOWN")) Down.TrySetResult();
            }).RunAsync(step, token);
        }
    }
}
