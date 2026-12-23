using System.Diagnostics;

namespace ASPAssistant.Core.Control;

public sealed record ControlStep(GameAction Action, string Text = "", string State = "pending",
    string? Problem = null, string? Preview = null, bool? Verified = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BatchReading? Reading { get; init; }
}
public sealed record ControlJob(string Id, string Source, string Mode, string State, ControlStep[] Steps,
    string? Reason, string? Message, DateTimeOffset StartedAt, DateTimeOffset? EndedAt);

public sealed class ControlLostException(string message) : IOException(message);
public sealed class ControlScreenException(string message) : Exception(message);

public sealed class ControlRunner(string directory, IActionCompiler compiler, Func<ControlFrame, CompiledAction, byte[]> render)
{
    private readonly object _gate = new();
    private CancellationTokenSource? _stop;
    private TaskCompletionSource<string>? _answer;
    private ControlJob? _job;
    private string? _reason;
    private readonly ControlBudget _budget = new(directory);
    private readonly string _pauseFile = Path.Combine(directory, "paused");
    private bool _paused = File.Exists(Path.Combine(directory, "paused"));
    internal TimeSpan ClientTimeout { get; init; } = TimeSpan.FromSeconds(20);
    private Timer? _clientTimer;
    private DateTimeOffset _clientDeadline;
    private long? _lastInput;
    public bool Paused { get { lock (_gate) return _paused; } }
    public ControlJob? Current { get { lock (_gate) return _job; } }
    public Task Completion { get; private set; } = Task.CompletedTask;
    public event Action<ControlJob>? Changed;

    public ControlJob Start(string source, string requested, string ceiling, GameAction[] actions,
        Func<GameAction, CancellationToken, Task<ControlFrame>> capture, Func<IGameInput> beginInput, Action? checkTarget = null)
    {
        static int Level(string mode) => mode switch
        {
            "dryRun" => 0, "confirm" => 1, "auto" => 2, _ => throw new ArgumentException("执行模式无效。")
        };
        lock (_gate)
        {
            if (_stop != null) throw new InvalidOperationException("上一批操作还没做完");
            var mode = Level(requested) < Level(ceiling) ? requested : ceiling;
            if (_paused && mode != "dryRun") throw new InvalidOperationException("玩家已接管。请执行 sa resume，或关闭后重新开启自动操作。");
            var job = new ControlJob(Guid.NewGuid().ToString("N"), source, mode, "running",
                actions.Select(a => new ControlStep(a)).ToArray(), null, null, DateTimeOffset.UtcNow, null);
            _job = job;
            _reason = null;
            _stop = new();
            if (source == "api" && mode != "dryRun")
            {
                _clientDeadline = job.StartedAt;
                _clientTimer = new Timer(_ =>
                {
                    lock (_gate)
                    {
                        if (_job?.Id != job.Id || _clientTimer == null) return;
                        if (DateTimeOffset.UtcNow >= _clientDeadline) Stop("timeout", job.Id);
                        else ScheduleClientTimer();
                    }
                });
                ObserveClient(job.Id, TimeSpan.Zero);
            }
            Changed?.Invoke(job);
            Completion = Task.Run(() => Execute(job, capture, beginInput, checkTarget, _stop.Token));
            return job;
        }
    }

    public void Confirm(string id, string answer)
    {
        lock (_gate)
            if (_job?.Id == id && answer is "run" or "skip") _answer?.TrySetResult(answer);
    }

    public void ObserveClient(string id, TimeSpan wait)
    {
        lock (_gate)
        {
            if (_job?.Id != id || _clientTimer == null) return;
            var until = DateTimeOffset.UtcNow + wait + ClientTimeout;
            var hardEnd = _job.StartedAt.AddSeconds(90);
            if (until > _clientDeadline) _clientDeadline = until < hardEnd ? until : hardEnd;
            ScheduleClientTimer();
        }
    }

    private void ScheduleClientTimer() =>
        _clientTimer!.Change(TimeSpan.FromMilliseconds(Math.Max(1, (_clientDeadline - DateTimeOffset.UtcNow).TotalMilliseconds)), Timeout.InfiniteTimeSpan);

    public void ObservePlayer(bool gameForeground)
    {
        lock (_gate)
        {
            if (_job == null) return;
            bool executing = _job.Mode != "dryRun" && _job.State == "running";
            if (!gameForeground && !executing) return;
            if (_job.Mode != "dryRun") Stop("input");
            Pause();
        }
    }

    private void Pause()
    {
        if (_paused) return;
        _paused = true;
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(_pauseFile, "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { AppLogger.Warn("Control", "已停止，本次接管状态无法写入配置目录。"); }
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (_stop != null) throw new InvalidOperationException("请等待当前操作松手后再继续。");
            if (File.Exists(_pauseFile)) File.Delete(_pauseFile);
            _paused = false;
        }
    }

    public void Stop(string reason, string? jobId = null)
    {
        lock (_gate)
        {
            if (_stop is null || _reason != null || jobId != null && _job?.Id != jobId) return;
            _reason = reason;
            _stop.Cancel();
            if (reason is "input" or "hotkey") Pause();
        }
    }

    private void Update(int index, ControlStep step, string state = "running")
    {
        lock (_gate)
        {
            var steps = (ControlStep[])_job!.Steps.Clone();
            if (step.State is "done" or "skipped") Audit(_job!, index, step);
            steps[index] = step;
            _job = _job with { Steps = steps, State = state };
            Changed?.Invoke(_job);
        }
    }

    private async Task Execute(ControlJob job, Func<GameAction, CancellationToken, Task<ControlFrame>> capture,
        Func<IGameInput> beginInput, Action? checkTarget, CancellationToken token)
    {
        int i = 0;
        string? failure = null, problem = null;
        IGameInput? input = null;

        int? batchRound = null;
        ControlFrame? observed = null;
        string? batchMatch = null;
        using var monitor = checkTarget == null ? null : new Timer(_ =>
        {
            try { checkTarget(); }
            catch (ControlLostException) { Stop("lost", job.Id); }
        }, null, 100, 100);
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(directory, job.Id));
            foreach (var old in folder.Parent!.EnumerateDirectories().Where(d => d.Name != job.Id && Guid.TryParseExact(d.Name, "N", out _))
                .OrderByDescending(d => d.CreationTimeUtc).Skip(19)) old.Delete(true);
            if (job.Mode != "dryRun" && job.Steps.Length > 0)
            {
                token.ThrowIfCancellationRequested();
                input = beginInput();
                if (input is PcGameInput pc) pc.Activate();
            }
            ControlFrame? nextFrame = null;
            int stage = 0;
            for (; i < job.Steps.Length; i++)
            {
                observed = null;
                token.ThrowIfCancellationRequested();
                var step = job.Steps[i] with { State = "running" };
                Update(i, step);
                if (nextFrame == null) stage = 0;
                // 就绪后的确认框遮住回合和对局信息；仅对已核实的同一步确认允许字段暂缺。
                bool readyDialog = nextFrame != null && step.Action is ReadyAction { On: true };
                bool Changed(ControlFrame frame) =>
                    batchRound != null && frame.State?.Round.Value != batchRound && (!readyDialog || frame.State?.Round.Value != null) ||
                    batchMatch != null && frame.MatchId != batchMatch && (!readyDialog || frame.MatchId != null);
                var before = observed = nextFrame ?? await capture(step.Action, token);
                nextFrame = null;
                if (Changed(before))
                { failure = "screen"; problem = "对局或回合已变化，请重新读取局面。"; break; }
                batchRound ??= before.State?.Round.Value;
                batchMatch ??= before.MatchId;
                var result = compiler.Compile(step.Action, before);
                if (result.Plan is not { } plan) { failure = result.Reason; problem = result.Problem; break; }
                var file = stage == 0 ? $"{i + 1}.png" : $"{i + 1}-{stage + 1}.png";
                var path = Path.Combine(folder.FullName, file);
                await File.WriteAllBytesAsync(path, render(before, plan), token);
                step = step with { Text = plan.Text, Preview = $"https://control.local/{job.Id}/{file}" };
                Update(i, step);
                if (job.Mode == "confirm")
                {
                    var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    lock (_gate) { _answer = answer; Update(i, step, "waitingConfirm"); }
                    var decision = await answer.Task.WaitAsync(token);
                    lock (_gate) _answer = null;
                    if (decision == "skip") { Update(i, step with { State = "skipped" }); continue; }
                    Update(i, step);
                    token.ThrowIfCancellationRequested();
                    if (input is PcGameInput confirmedPc) confirmedPc.Activate();
                    before = observed = await capture(step.Action, token);
                    result = compiler.Compile(step.Action, before);
                    if (result.Plan is null) { failure = result.Reason; problem = result.Problem; break; }
                    // 重截后坐标会有一两像素的识别抖动，只比对动作描述（目标是谁、在哪格）
                    if (plan.Text != result.Plan.Text)
                    { failure = "mismatch"; problem = "确认期间目标已变化。"; break; }
                    plan = result.Plan;
                }
                token.ThrowIfCancellationRequested();
                var round = before.State?.Round.Value;
                if (Changed(before))
                { failure = "screen"; problem = "对局或回合已变化，请重新读取局面。"; break; }
                var limit = _budget.Reserve(before.MatchId ?? batchMatch, round ?? batchRound, before.ConfirmedOpening);
                if (limit != null) { failure = "limit"; problem = limit; break; }
                if (job.Mode == "dryRun") { Update(i, step with { State = "done" }); continue; }
                token.ThrowIfCancellationRequested();
                // 预留完整操作和松手的时间，避免倒计时或客户端期限落在两次购买点击之间。
                var deadline = plan.RestEndsAt;
                lock (_gate)
                    if (_clientTimer != null && (deadline == null || _clientDeadline < deadline)) deadline = _clientDeadline;
                if (deadline is { } until && until - DateTimeOffset.UtcNow <= RequiredTime(plan))
                { failure = "timeout"; problem = "剩余时间不足以完成本动作。"; break; }
                using var restTimer = plan.RestEndsAt is { } restEnd
                    ? new Timer(_ => Stop("timeout", job.Id), null,
                        TimeSpan.FromMilliseconds(Math.Max(1, (restEnd - DateTimeOffset.UtcNow).TotalMilliseconds)), Timeout.InfiniteTimeSpan)
                    : null;
                // 两个动作之间也沿用上一次输入结束的时间。
                observed = null;
                foreach (var command in plan.Steps)
                {
                    if (_lastInput is long last)
                    {
                        var delay = TimeSpan.FromMilliseconds(250) - Stopwatch.GetElapsedTime(last);
                        if (delay > TimeSpan.Zero) await Task.Delay((int)Math.Ceiling(delay.TotalMilliseconds), token);
                    }
                    token.ThrowIfCancellationRequested();
                    checkTarget?.Invoke();
                    try { await input!.RunAsync(command, token); }
                    finally { _lastInput = Stopwatch.GetTimestamp(); }
                }
                await Task.Delay(plan.SettleMs, token);
                var after = observed = await capture(step.Action, token);
                var verification = compiler.Verify(step.Action, before, after);
                if (verification.Ok != true)
                {
                    await Task.Delay(800, token);
                    after = observed = await capture(step.Action, token);
                    verification = compiler.Verify(step.Action, before, after);
                    if (verification.Ok != true)
                    {
                        string extension = after.Image[0] == 0xff ? "jpg" : "png";
                        await File.WriteAllBytesAsync(Path.Combine(folder.FullName, $"{i + 1}-after.{extension}"), after.Image, token);
                        if (verification.Dismiss is { } dismiss && after.MatchId == before.MatchId
                            && after.State?.Round.Value == before.State?.Round.Value)
                        {
                            token.ThrowIfCancellationRequested();
                            checkTarget?.Invoke();
                            await input!.RunAsync(dismiss, token);
                            _lastInput = Stopwatch.GetTimestamp();
                        }
                        Update(i, step with { Verified = verification.Ok });
                        failure = "verify"; problem = verification.Problem ?? "画面核对未通过。"; break;
                    }
                }
                if (plan.Continue && verification.Ok == true && !verification.Complete)
                {
                    nextFrame = after;
                    stage++;
                    i--;
                    continue;
                }
                Update(i, step with { State = "done", Verified = verification.Ok, Problem = verification.Problem, Reading = after.Reading });
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e)
        {
            failure = e is ControlLostException ? "lost" : e is ControlScreenException ? "screen" : "error";
            problem = e.Message;
        }
        finally
        {
            // 玩家接管或窗口失效后，清理只松开已按住的键钮。
            if (input is PcGameInput pc && (token.IsCancellationRequested || failure == "lost")) pc.RelinquishCursor();
            (input as IDisposable)?.Dispose();
            lock (_gate)
            {
                var reason = _reason ?? failure;
                // 断线可能由目标监视器发现，也可能由正在执行的 ADB 输入直接报告。
                if (job.Mode != "dryRun" && (_reason == "lost" || failure == "lost")) Pause();
                var state = reason == null ? "done" : _reason != null || reason == "lost" ? "stopped" : "failed";
                var steps = _job!.Steps.Select((s, n) => s.State is "pending" or "running"
                    ? s with { State = n == i && state == "failed" ? "failed" : "cancelled", Problem = n == i ? problem : null,
                        Reading = n == i && job.Mode != "dryRun" ? observed?.Reading : null }
                    : s).ToArray();
                _job = _job with { State = state, Steps = steps, Reason = reason,
                    Message = reason == null ? null : $"第 {Math.Min(i + 1, steps.Length)} 步：{problem ?? StopText(reason)}", EndedAt = DateTimeOffset.UtcNow };
                for (int n = 0; n < steps.Length; n++)
                    if (steps[n].State is "failed" or "cancelled") Audit(_job, n, steps[n]);
                _answer = null;
                _clientTimer?.Dispose();
                _clientTimer = null;
                _stop!.Dispose();
                _stop = null;
                AppLogger.Info("Control", $"{job.Id} {job.Source} {job.Mode} {state} {reason} 步骤={Math.Min(i + 1, steps.Length)}");
                Changed?.Invoke(_job);
            }
        }
    }

    internal static TimeSpan RequiredTime(CompiledAction plan) => TimeSpan.FromMilliseconds(
        2000 + plan.SettleMs + plan.Steps.Sum(s => 250 + (s switch
        {
            DragStep d => d.HoldMs + d.MoveMs + d.ReleaseMs,
            WaitStep w => w.Ms,
            _ => 100
        })));

    internal static string AuditLine(ControlJob job, int index, ControlStep step) =>
        $"{job.Id} {job.Source} {job.Mode} #{index + 1} {step.Action.GetType().Name} {step.State} {job.Reason}";

    private static void Audit(ControlJob job, int index, ControlStep step) =>
        AppLogger.Info("Control", AuditLine(job, index, step));

    private static string StopText(string reason) => reason switch
    {
        "disabled" => "自动操作已关闭", "lost" => "游戏连接已断开", "hotkey" => "按下停止键",
        "input" => "检测到玩家输入，请明确继续后再下发", "timeout" => "已超过安全执行时限", _ => "已停止"
    };
}
