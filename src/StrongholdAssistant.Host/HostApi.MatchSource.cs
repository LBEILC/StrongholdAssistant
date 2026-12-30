using System.Text.Json;
using ASPAssistant.Core.Data;

namespace StrongholdAssistant.Host;

internal sealed record MatchSourceState(string Mode, string Status);

public sealed partial class HostApi
{
    private const string ScreenshotRequired = "请先在设置中选择截图识别。";
    private MatchSources? _sources;
    private bool OfflinePreview => _sources is { Live: false };
    private bool LiveMatchSource => _sources is { Live: true, State.Mode: "passive" };
    private bool ProjectingFrames => _sources is { Live: false } or { State.Mode: "passive" };
    internal object? ScreenshotSession => _sources?.ScreenshotSession;
    internal bool ScreenshotsAllowed => _sources == null || ScreenshotSession != null;
    internal bool StoppingSource => _sources is { Stopping: true };
    private bool LiveCheck { get; set; }
    private bool Isolated => OfflinePreview || LiveCheck;

    internal void EnableLive(Action startScreenshots, Func<Task, Task> stopScreenshots,
        Func<Action<ReplayFrame>, IDisposable?> subscribe)
    {
        _sources = new(this, subscribe, startScreenshots, stopScreenshots);
        _sources.Start();
    }

#if DEBUG
    internal void EnableLiveCheck(Func<Action<ReplayFrame>, IDisposable?> subscribe)
    {
        LiveCheck = true;
        Settings = OfflineSettings(Settings);
        EnableLive(() => { }, pending => pending, subscribe);
    }
#endif

    internal Task StopLiveAsync() => _sources is { Live: true } ? _sources.CloseAsync() : Task.CompletedTask;

    internal void SetScreenshotStatus(string status) => _sources?.SetScreenshotStatus(status);

    // 预览不连接控制器。截图分支等待输入，测试可给任一分支绑定离线生产者。
    internal void EnablePreview(Action<Action<ReplayFrame>> passive, Action<Action<ReplayFrame>> screenshot)
    {
        _sources = new(this, send => { passive(send); return null; }, null, null, screenshot);
        _sources.Start();
    }

    private static SettingsDto OfflineSettings(SettingsDto settings) => settings with
    {
        Control = new(), CloudSync = new(false, null, null, null, []), AutoCheckUpdate = false,
        PlazaNotices = false, ShareIncome = false, Collect = false, ShopAdvice = false, RunAsAdmin = false
    };

    private sealed class MatchSources(HostApi api, Func<Action<ReplayFrame>, IDisposable?> passive,
        Action? startScreenshots, Func<Task, Task>? stopScreenshots, Action<Action<ReplayFrame>>? previewScreenshot = null)
    {
        private readonly string _path = Path.Combine(api.DataDirectory, "match-source.json");
        private int _generation;
        private IDisposable? _subscription;
        private Task? _stopping;
        private bool _closed;
        public bool Live => startScreenshots != null;
        public bool Stopping => _closed || _stopping != null;
        public volatile object? ScreenshotSession;
        private long _matchId, _sequence;
        private int? _round;
        private bool _cleared;
        private readonly Dictionary<string, RoundEnemy?> _edits = [];
        private int? _editRound;
        private string _editedAt = "";
        public MatchSourceState State { get; private set; } = new("passive", "waiting");

        private void SetState(MatchSourceState state, BattleStage? stage = null)
        {
            State = state;
            if (Live) api._diagnostics.RecordMatchSource(state, stage);
        }

        public void Start()
        {
            bool screenshot = File.Exists(_path) && File.ReadAllText(_path) == "\"screenshot\"";
            SetState(new(screenshot ? "screenshot" : "passive", "waiting"));
            Connect();
        }

        public async Task<MatchSourceState> SelectAsync(string mode)
        {
            if (mode is not ("passive" or "screenshot")) throw new ArgumentException("对局来源无效。");
            if (Stopping || mode == State.Mode) return State;
            // 写入失败时原订阅、回调和当前局都保持不变。
            UserJsonFile.Write(_path, JsonSerializer.Serialize(mode));
            if (Live)
            {
                await StopAsync();
                if (_closed) return State;
                _stopping = null;
                // 两个实时生产者的局号没有对应关系。回切后新订阅可从第一局开始。
                _matchId = 0;
                _cleared = false;
                ClearEdits();
            }
            SetState(new(mode, "waiting"));
            _sequence = 0;
            _round = _editRound;
            Connect();
            return State;
        }

        public Task CloseAsync()
        {
            _closed = true;
            return StopAsync();
        }

        private Task StopAsync()
        {
            if (_stopping != null) return _stopping;
            ++_generation;
            if (api.LiveMatchSource) api.ResetStrategyAdvice();
            _subscription?.Dispose();
            _subscription = null;
            bool scanning = ScreenshotSession != null;
            ScreenshotSession = null;
            return _stopping = StopProducersAsync(scanning);
        }

        private async Task StopProducersAsync(bool scanning)
        {
            var roster = api.StopRosterScanAsync();
            if (!scanning) { await roster; return; }
            // 先发出停止信号。窗口立即暂停扫描，等用到同一连接的任务退出后再释放。
            await stopScreenshots!(Task.WhenAll(roster, api.StopControlAsync(), api.WaitForRecordingAsync()));
            api.ClearScreenshotState();
        }

        public void SetScreenshotStatus(string status)
        {
            if (ScreenshotSession == null || State.Status == status) return;
            SetState(new(State.Mode, status));
            api.Changed?.Invoke("matchSource", State);
        }

        private void Connect()
        {
            if (Live)
            {
                // 先撤下旧局，再绑定生产者。即使在订阅时同步发来首帧，也不能继承旧局的人工选择。
                api.ApplyFrame(null, true);
                if (State.Mode == "screenshot")
                {
                    ScreenshotSession = new();
                    startScreenshots!();
                    return;
                }
            }
            int generation = ++_generation;
            bool received = false;
            void Publish(ReplayFrame frame)
            {
                if (generation != _generation) return;
                if (frame.MatchId > 0 && (frame.MatchId < _matchId || _cleared && frame.MatchId == _matchId)) return;
                bool next = frame.MatchId > _matchId;
                bool changedMatch = next && _matchId != 0;
                if (next)
                {
                    _matchId = frame.MatchId;
                    _cleared = false;
                    _sequence = 0;
                    _round = null;
                    ClearEdits();
                }
                if (frame.Status == "waiting")
                {
                    // 版本确认前的等待帧与就绪帧共用帧序。无帧序的初始状态也不能清空新结果。
                    if (_sequence > 0 && frame.Sequence <= _sequence) return;
                    _sequence = frame.Sequence;
                }
                else if (frame.Status == "ready")
                {
                    if (frame.Sequence <= _sequence || frame.Round < _round || _round != null && frame.Round == null) return;
                    _sequence = frame.Sequence;
                    if (frame.Round != _editRound) ClearEdits();
                    _round = frame.Round;
                }
                else
                {
                    if (frame.Sequence > 0 && frame.Sequence <= _sequence) return;
                    if (frame.Sequence > 0) _sequence = frame.Sequence;
                    if (!Live) ++_generation;
                }
                SetState(new(State.Mode, frame.Status), frame.FailureStage);
                received = true;
                api.ApplyFrame(frame.Status == "ready" ? frame : null, changedMatch);
            }
            if (State.Mode == "passive") _subscription = passive(Publish);
            else previewScreenshot!(Publish);
            if (!Live && !received) api.ApplyFrame(null, false);
        }

        private void ClearEdits()
        {
            _edits.Clear();
            _editRound = null;
        }

        public RoundEnemies EditEnemy(ReplayFrame frame, string name, string? id, bool present)
        {
            _editRound = frame.Round;
            _editedAt = DateTimeOffset.UtcNow.ToString("O");
            bool read = frame.LocalEnemies?.Enemies.Any(e => e.Name == name) == true;
            if (read == present) _edits.Remove(name);
            else _edits[name] = present ? new(id, name, "manual") : null;
            return Enemies(frame) ?? new(frame.Round!.Value, _editedAt, []);
        }

        public RoundEnemies? Enemies(ReplayFrame? frame)
        {
            var input = frame?.LocalEnemies;
            if (frame?.Round is not int round || round != _editRound || _edits.Count == 0) return input;
            // 只记用户决定。新输入没有这个敌人时，旧来源的移除项也不能带过来。
            var added = _edits.Values.OfType<RoundEnemy>().ToArray();
            if (input == null && added.Length == 0) return null;
            var read = input?.Enemies ?? [];
            return new(round, _editedAt, [.. read.Where(e => !_edits.ContainsKey(e.Name)), .. added])
            {
                Removed = read.Where(e => _edits.TryGetValue(e.Name, out var edit) && edit == null).ToArray()
            };
        }

        public void Clear()
        {
            if (!Live) ++_generation;
            ClearEdits();
            _cleared = true;
            // 清空本局不会重启已因权限或系统组件不可用而停止的订阅。
            if (!Live || State.Status is not ("componentUnavailable" or "denied"))
                SetState(new(State.Mode, "waiting"));
            api.ApplyFrame(null, true);
        }
    }

    private void ClearScreenshotState()
    {
        ClearMatchData();
        _latestBoardFrame = _scanShot = null;
        _collectionRaw = null;
        _collectionFrame = null;
        _detectedTheme = null;
        _control = null;
        _controlCapture = null;
        _controlScanner = null;
        _controlTarget = null;
        _controlDevice = null;
        ReadCurrentField = null;
        _captureInformation = null!;
        _shopReader = null;
        _turnChanged.TrySetResult();
        _turnChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_jobs)
        {
            _latestJob = null;
            _jobs.Clear();
        }
    }

    private void ApplyFrame(ReplayFrame? frame, bool newMatch)
    {
        var previous = Match;
        if (newMatch)
        {
            _manualBans.Clear();
            _liveIncomes = [];
            _liveStrategyCleared = false;
        }
        var live = LiveMatchSource ? frame : null;
        if (newMatch || live == null) ResetStrategyAdvice();
        // 正式禁用盟约只影响盟约选择；赛前候选和头像格子都不是禁用干员。
        var editsById = previous.Covenants.Where(c => !newMatch && c.SelectionSource == "confirmed").ToDictionary(c => c.Id);
        var covenants = _covenants.Select(c => _ids[c.Name])
            .Where(id => frame == null || frame.Bans != null || editsById.ContainsKey(id))
            .Select(id => editsById.GetValueOrDefault(id) ?? new CovenantState(id, frame?.Bans?.Contains(id) == true)
                { SelectionSource = frame?.Bans == null ? null : "read" }).ToArray();
        bool keepStrategy = !newMatch && previous.StrategySource == "manual";
        var strategy = keepStrategy ? previous.StrategyId : _liveStrategyCleared ? null : live?.StrategyId;
        bool manual = keepStrategy || editsById.Count > 0 || _manualBans.Count != 0;
        bool opening = frame?.Mode != null || frame?.Bans != null || live?.StrategyId != null;
        Match = new(manual ? "manual" : opening ? "recognized" : "none",
            strategy, covenants, _manualBans.Where(p => p.Value).Select(p => p.Key).ToArray(),
            live?.Round == 15 ? live.HiddenBossId : live?.BossId, live?.EnemyTypes ?? [], opening ? frame!.At : null)
        {
            ReplayTable = _sources!.State is { Mode: "passive", Status: "ready" } && frame != null
                ? new(frame.MatchId, frame.Sequence, frame.Round, frame.Board, frame.Bench, frame.Shop) : null,
            Replay = frame, Mode = frame?.Mode, Solo = frame?.Mode?.Id.StartsWith("mode_single_", StringComparison.Ordinal) == true,
            StrategySource = keepStrategy ? "manual" : strategy != null ? "recognized" : null,
            Economy = live != null ? LiveEconomy(live, strategy) : null,
            RoundEnemies = _sources!.Enemies(frame), CovenantBar = frame?.Layers ?? []
        };
        ApplyLiveFeatures(frame, newMatch);
        if (live != null) ScheduleStrategyAdvice();
        RecomputeTracking(publishingMatch: true);
        Changed?.Invoke("match", Match);
        Changed?.Invoke("matchSource", _sources!.State);
    }
}
