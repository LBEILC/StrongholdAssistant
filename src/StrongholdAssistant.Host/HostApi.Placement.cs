using System.Text.Json;
using ASPAssistant.Core.Models;
using ASPAssistant.Core.Placement;

namespace StrongholdAssistant.Host;

public sealed partial class HostApi
{
    private PlacementAdapter _placementAdapter = null!;
    private readonly object _placementGate = new();
    private CancellationTokenSource? _placementStop;
    private string? _placementSignature;
    private FieldState? _placementField;
    private bool _placementReady;
    private int _placementGeneration;
    private PlacementResult? _placement;
    private Task _placementWork = Task.CompletedTask;
    private bool _publishingManualField;
    public PlacementResult? Placement { get { lock (_placementGate) return _placement; } }
    public event Action<OverlayPlacementPlan?>? PlacementOverlayChanged;

    public static OverlayPlacementPlan? ToOverlayPlacement(PlacementResult? result) => result is null ? null
        : new(result.BasedOn, result.Moves.Select(move =>
            new OverlayPlacementMove(move.Operator, move.From, move.To, move.Facing)).ToArray());

    private void NotifyPlacement(PlacementResult? result)
    {
        Changed?.Invoke("placement", result!);
        PlacementOverlayChanged?.Invoke(LiveMatchSource ? null : ToOverlayPlacement(result));
    }

    private async Task InitializePlacementAsync(string directory)
    {
        _placementAdapter = await PlacementAdapter.LoadAsync(directory);
        InitializeLiveField(directory);
        Changed += (kind, _) =>
        {
            if (!_publishingManualField && kind is "field" or "match" or "roster") SchedulePlacement();
        };
    }

    private void ResetPlacement(bool force = true)
    {
        lock (_placementGate)
        {
            if (!force && _placementSignature == "") return;
            _previewStop?.Cancel();
            _placementStop?.Cancel();
            _placementGeneration++;
            _placementSignature = "";
            _placementField = null;
            _placementReady = false;
            _placement = null;
        }
        NotifyPlacement(null);
    }

    private void SchedulePlacement() => SchedulePlacementCore(false);

    private string? PlacementVersion(MatchInfo match) => match.Replay is { } replay
        ? replay.Version is { } version ? $"act3autochess@{version}" : null
        : _gameDataVersion;

    private PlacementInput PlacementRequest(FieldState field, int round, MatchInfo match, SettingsDto settings)
    {
        var snapshot = new PlacementField(field.MapId, field.UpdatedAt, field.Units
            .OrderBy(u => u.Zone, StringComparer.Ordinal).ThenBy(u => u.Row).ThenBy(u => u.Col)
            .Select(u => new PlacementUnit(u.Zone, u.Col, u.Row, u.Operator, u.Status == "auto" ? "sure" : u.Status, u.Elite,
                u.Equipment?.OrderBy(e => e.Name, StringComparer.Ordinal).ThenBy(e => e.Elite).ToArray())
                { Facing = u.Facing }).ToArray())
        {
            Summons = (field.Summons ?? []).OrderBy(s => s.Zone, StringComparer.Ordinal).ThenBy(s => s.Row).ThenBy(s => s.Col).ToArray()
        };
        var bar = match.CovenantBar.Where(b => _covenants.Any(c => c.HasLayers && _ids[c.Name] == b.Id))
            .OrderBy(b => b.Id, StringComparer.Ordinal).Select(b => new PlacementLayers(b.Id, b.Layers)).ToArray();
        var enemies = match.RoundEnemies?.Round == round ? match.RoundEnemies.Enemies.Select(e => e.Name)
            .Distinct().Order(StringComparer.Ordinal).ToArray() : [];
        // 手动识别的回合可能与经济读数不同。按这张棋盘选阶段，旧阵容推断出的盟约不代表玩家意图。
        var stage = _trackingTarget is { } target ? TrackingStageView(target, _trackingSession.Stage, round) : null;
        var goals = stage is { GoalsInferred: false, Goals.Length: > 0 }
            ? stage.Goals.Select(g => CovenantName(g.Id)).Distinct().Order(StringComparer.Ordinal).ToArray() : null;
        return new(snapshot, round, match.Mode?.Id, match.Solo, match.BossId,
            match.EnemyTypes.Distinct().Order(StringComparer.Ordinal).ToArray(), enemies, bar, match.StrategyId,
            ReadRoster(), settings.OperatorDefaults.ToDictionary(p => p.Key, p => p.Value.Skill), settings.PlacementGoal)
        {
            GameDataVersion = PlacementVersion(match),
            Hp = match.Replay?.Round == round ? match.Replay.Hp : null,
            Level = match.Economy?.Round == round ? match.Economy.Level : null,
            Modules = settings.OperatorDefaults.ToDictionary(p => p.Key, p => p.Value.Module),
            LayerTargets = goals,
        };
    }

    private static string PlacementSignature(PlacementInput input)
    {
        // 只比较候选人实际使用的配置，忽略名册读取时间、皮肤和其他干员的改动。
        var operators = input.Field.Units.Select(u => u.Operator).OfType<string>().Distinct().Select(name =>
        {
            var op = input.Roster!.Operators.FirstOrDefault(o => o.Name == name);
            return new { name, potential = op?.Potential, prototype = op?.Prototype,
                skill = op?.Skill ?? input.Skills.GetValueOrDefault(name),
                module = op?.Module ?? input.Modules.GetValueOrDefault(name) };
        });
        return JsonSerializer.Serialize(new
        {
            input.Field.MapId, input.Field.Units, input.Field.Summons, input.Round, input.Mode, input.Solo,
            input.BossId, input.EnemyTypes, input.RoundEnemyNames, input.CovenantBar, input.StrategyId,
            input.Goal, input.LayerTargets, input.GameDataVersion, input.Hp, input.Level, operators
        }, JsonOptions);
    }

    private void SchedulePlacementCore(bool force)
    {
        bool live = LiveMatchSource;
        bool automatic = !force && (live || Settings.FieldAuto);
        var observed = force || automatic ? Field : null;
        var match = Match;
        lock (_placementGate)
        {
            // 商店建议可能更新内部识别状态。手动模式下切换目标仍以小棋盘上次请求的快照为准。
            var field = force || automatic ? observed : _placementField;
            if (!force && !automatic && field is null) return;
            var round = automatic && !live ? match.Economy?.Round : field?.Round;
            if (field?.MapId is not null && round is > 0 && field.Units.Any(u => u.Zone == "board")
                && (!live || CanPlaceLiveField(field, match)))
            {
                var input = PlacementRequest(field, round.Value, match, Settings);
                SchedulePlacementLocked(field, input, force, automatic);
                return;
            }
        }
        ResetPlacement(force);
    }

    private void SchedulePlacementLocked(FieldState field, PlacementInput input, bool force, bool automatic)
    {
        var signature = PlacementSignature(input);
        bool changedTime = field.UpdatedAt != _placementField?.UpdatedAt;
        if (changedTime || signature != _placementSignature) _previewStop?.Cancel();
        _placementField = field;
        if (signature == _placementSignature)
        {
            // 在算或已排队等窗口发布时共用同一次结果。手动识别即使时间没变也要回推，结束等待。
            if (_placementReady && (force || changedTime))
            {
                var reused = _placement;
                int reusedGeneration = _placementGeneration;
                _placementWork = Task.Run(() => PublishPlacement(reused, reusedGeneration));
            }
            return;
        }
        _placementSignature = signature;
        _placementReady = false;
        int generation = ++_placementGeneration;
        _placementStop?.Cancel();
        var stop = new CancellationTokenSource();
        _placementStop = stop;
        var timing = force ? ASPAssistant.Core.Services.FieldRecognitionTiming.Active : null;
        _placementWork = Task.Run(async () =>
        {
            try
            {
                if (automatic) await Task.Delay(1000, stop.Token);
                var result = _placementAdapter.Compute(input, stop.Token,
                    input.Solo && input.Mode == "mode_single_20" ? PlacementModel.Predictor : null);
                if (result is not null)
                {
                    lock (_placementGate)
                        if (generation == _placementGeneration)
                            _diagnostics.RecordPlacement(field, input, result,
                                _boardRouteStore.IsBossRound(input.Round!.Value, input.Solo, input.Mode));
                }
                PublishPlacement(result, generation, timing is null ? null : () =>
                {
                    timing.Mark("placementReady");
                    Collect(DateTimeOffset.UtcNow, b => b.Log("recognize", new
                    {
                        requestId = timing.RequestId, phase = "placement", stages = timing.Snapshot(),
                        milliseconds = timing.Snapshot()["placementReady"], basedOn = field.UpdatedAt
                    }));
                });
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally
            {
                lock (_placementGate)
                {
                    if (_placementStop == stop) _placementStop = null;
                    stop.Dispose();
                }
            }
        });
    }

    private void PublishPlacement(PlacementResult? result, int generation, Action? published = null)
    {
        // 消息桥会同步切到窗口线程；不能持有计算锁等待它，否则 placement() 可能互锁。
        if (DialogOwner?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => PublishPlacement(result, generation, published));
            return;
        }
        lock (_placementGate)
        {
            if (generation != _placementGeneration || LiveMatchSource && StoppingSource) return;
            // 仅同一计算输入能借用新时间，不能把旧推荐贴到尚未调度的新局面。
            _placementReady = true;
            _placement = result is not null && _placementField?.UpdatedAt is { } at && at != result.BasedOn
                ? result with { BasedOn = at } : result;
            result = _placement;
        }
        NotifyPlacement(result);
        published?.Invoke();
    }
}
