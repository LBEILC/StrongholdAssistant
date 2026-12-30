using ASPAssistant.Core.Data;
using System.Text.Json;
using ASPAssistant.Core.Models;

namespace StrongholdAssistant.Host;

public sealed record RoundMoney(int Round, int StartMoney);
public sealed record LocalMatchRecord(GameModeInfo? Mode, bool Solo, string? StrategyId, CovenantState[] Covenants,
    string[] BannedOperators, string? BossId, LineupDto? Lineup, RoundMoney[] Rounds, int? LastRound, string LastSeenAt);
public sealed record MatchRecord(string Id, string Time, LocalMatchRecord? Local, SklandRecord? Skland);

public sealed partial class HostApi
{
    private readonly object _historyGate = new();
    private List<MatchRecord> _history = [];
    private HashSet<string> _deletedSklandIds = [];
    private sealed record HistoryDocument(List<MatchRecord> Records, HashSet<string> DeletedSklandIds);

    private void SaveHistory()
    {
        SaveHistoryFile("history-deleted-skland.json", _deletedSklandIds);
        SaveHistoryFile("history.json", _history);
    }

    private string[] DeletedSklandIds()
    {
        lock (_historyGate) return _deletedSklandIds.ToArray();
    }
    private string? _activeRecord, _confirmedOpeningRecord;

    private void LoadHistory()
    {
        var history = UserJsonFile.Read(Path.Combine(DataDirectory, "history.json"), text =>
        {
            using var json = JsonDocument.Parse(text);
            return json.RootElement.ValueKind == JsonValueKind.Array
                ? new HistoryDocument(json.RootElement.Deserialize<List<MatchRecord>>(JsonOptions)!, [])
                : json.RootElement.Deserialize<HistoryDocument>(JsonOptions);
        });
        if (history is not null)
        {
            _history = history.Records;
            _deletedSklandIds = history.DeletedSklandIds;
        }
        _deletedSklandIds.UnionWith(UserJsonFile.Read(Path.Combine(DataDirectory, "history-deleted-skland.json"),
            text => JsonSerializer.Deserialize<string[]>(text, JsonOptions)) ?? []);
        _history.RemoveAll(r => r.Skland is { } skland && _deletedSklandIds.Contains(skland.Id));
        _baseMoney = UserJsonFile.Read(Path.Combine(DataDirectory, "base-money.json"),
            text => JsonSerializer.Deserialize<Dictionary<string, int>>(text, JsonOptions)) ?? [];
    }

    private void SaveHistoryFile<T>(string name, T value) =>
        UserJsonFile.Write(Path.Combine(DataDirectory, name), JsonSerializer.Serialize(value, JsonOptions));

    private void BeginHistory(bool confirmedOpening)
    {
        CompleteHistory();
        ClearEconomy();
        ResetMatchReading();
        ResetStrategyAdvice();
        Match = Match with { StrategyId = null, StrategySource = null, RoundEnemies = null, CustomPicks = null };
        string now = DateTimeOffset.UtcNow.ToString("O");
        _activeRecord = Guid.NewGuid().ToString("N");
        _confirmedOpeningRecord = confirmedOpening ? _activeRecord : null;
        // 序列化复制快照，之后编辑目标阵容不会修改历史。
        var lineup = _trackingTarget is null ? null : JsonSerializer.Deserialize<LineupDto>(JsonSerializer.Serialize(_trackingTarget, JsonOptions), JsonOptions);
        _history.Add(new(_activeRecord, now, new(Match.Mode, Match.Solo, Match.StrategyId,
            Match.Covenants.ToArray(), Match.BannedOperators.ToArray(), Match.BossId, lineup, [], null, now), null));
        SaveHistory();
    }

    private void RecordRecognizedMatch(bool newMatch, bool opening)
    {
        if (newMatch || opening && !_openingObserved) ResetField();
        lock (_historyGate)
        {
            if (newMatch || _activeRecord is null) BeginHistory(opening);
            _openingObserved |= opening;
            int index = _history.FindIndex(r => r.Id == _activeRecord);
            if (index < 0) return;
            var record = _history[index];
            _history[index] = record with { Local = record.Local! with { Mode = Match.Mode, Solo = Match.Solo,
                StrategyId = Match.StrategyId, Covenants = Match.Covenants.ToArray(), BannedOperators = Match.BannedOperators.ToArray(),
                BossId = Match.BossId, LastSeenAt = DateTimeOffset.UtcNow.ToString("O") } };
            SaveHistory();
        }
    }

    private void UpdateHistoryRound(int round, int? start, string now)
    {
        int index = _history.FindIndex(r => r.Id == _activeRecord);
        if (index < 0) return;
        var record = _history[index];
        var local = record.Local!;
        var rounds = local.Rounds;
        if (start is { } money && !rounds.Any(r => r.Round == round)) rounds = [.. rounds, new(round, money)];
        _history[index] = record with { Local = local with { Rounds = rounds, LastRound = round, LastSeenAt = now } };
        SaveHistory();
    }

    public MatchRecord[] History()
    {
        lock (_historyGate) return _history.OrderByDescending(r => DateTimeOffset.Parse(r.Time))
            .Select(r => r.Local is { } local ? r with { Local = local with
            {
                Rounds = local.Rounds.Where(s => s.Round is >= 1 and <= 15).ToArray(),
                LastRound = local.LastRound is >= 1 and <= 15 ? local.LastRound : null
            } } : r).ToArray();
    }

    public void DeleteRecord(string id)
    {
        lock (_historyGate)
        {
            foreach (var record in _history.Where(r => r.Id == id && r.Skland is not null))
                _deletedSklandIds.Add(record.Skland!.Id);
            _history.RemoveAll(r => r.Id == id);
            SaveHistory();
        }
    }

    public MatchRecord[] SaveSklandRecords(SklandRecord[] records)
    {
        if (records is null || records.Any(r => r is null || string.IsNullOrEmpty(r.Id)
            || r.Time is not null && !DateTimeOffset.TryParse(r.Time, out _)
            || r.StartTime is not null && !DateTimeOffset.TryParse(r.StartTime, out _)
            || r.Mode is not ("SINGLE" or "MULTI"))) throw new ArgumentException("战绩数据无效，请重新从森空岛读取。");
        lock (_historyGate)
        {
            foreach (var skland in records.OrderBy(r => DateTimeOffset.TryParse(r.Time ?? r.StartTime, out var date) ? date : DateTimeOffset.MaxValue))
            {
                if (_deletedSklandIds.Contains(skland.Id)) continue;
                int index = _history.FindIndex(r => r.Skland?.Id == skland.Id);
                if (index >= 0)
                {
                    var existing = _history[index];
                    _history[index] = existing with { Skland = Refresh(existing.Skland!, skland) };
                    continue;
                }
                if ((skland.StartTime ?? skland.Time) is not { } time) continue;
                var end = skland.Time is null ? (DateTimeOffset?)null : DateTimeOffset.Parse(skland.Time);
                // 多条本地记录都满足时间窗时，沿用开始时间最近的一条。
                var match = _history.Where(r => r.Local is { } local && r.Skland is null
                    && local.Solo == (skland.Mode == "SINGLE") && end >= DateTimeOffset.Parse(r.Time)
                    && end <= DateTimeOffset.Parse(local.LastSeenAt).AddMinutes(30))
                    .OrderByDescending(r => DateTimeOffset.Parse(r.Time)).FirstOrDefault();
                if (match is not null) _history[_history.IndexOf(match)] = match with { Skland = skland };
                else _history.Add(new(Guid.NewGuid().ToString("N"), time, null, skland));
            }
            SaveHistory();
            return History();
        }
    }

    // 同一战绩的补充数据可能只含一部分干员或首领。同编号按出现顺序逐个配对。
    private static T[] RefreshList<T>(T[] old, T[] fresh, Func<T, T, bool> matches, Func<T, T, T> merge)
    {
        var rest = old.ToList();
        var result = new List<T>();
        foreach (var item in fresh)
        {
            int i = rest.FindIndex(previous => matches(previous, item));
            result.Add(i < 0 ? item : merge(rest[i], item));
            if (i >= 0) rest.RemoveAt(i);
        }
        return [.. result, .. rest];
    }

    private static SklandRecord Refresh(SklandRecord old, SklandRecord fresh)
    {
        var squad = RefreshList(old.Operators, fresh.Operators, (a, b) => a.Id == b.Id,
            (a, b) => b with
            {
                Elite = a.Elite || b.Elite, Skill = b.Skill ?? a.Skill, Module = b.Module ?? a.Module,
                Equipment = a.Equipment is null ? b.Equipment : b.Equipment is null ? a.Equipment :
                    Enumerable.Range(0, Math.Max(a.Equipment.Length, b.Equipment.Length))
                        .Select(i => b.Equipment.ElementAtOrDefault(i) ?? a.Equipment.ElementAtOrDefault(i)).ToArray()
            });
        // 旧版只存扁平列表。部分补齐时保留未能归属的装备，重复装备按件数匹配。
        var equipped = squad.SelectMany(o => o.Equipment ?? []).OfType<string>().ToArray();
        var flat = fresh.Equipment.Length >= old.Equipment.Length ? fresh.Equipment : old.Equipment;
        var bosses = RefreshList(old.Bosses, fresh.Bosses,
            (a, b) => a.Id == b.Id && (a.Hidden == b.Hidden || a.Hidden is null || b.Hidden is null),
            (a, b) => b with { Killed = b.Killed ?? a.Killed, Hidden = b.Hidden ?? a.Hidden });
        return fresh with
        {
            StrategyId = fresh.StrategyId ?? old.StrategyId,
            Operators = squad, Equipment = equipped.Length >= flat.Length ? equipped : flat,
            Success = fresh.Success ?? old.Success, PassRound = fresh.PassRound ?? old.PassRound,
            CoinSpent = fresh.CoinSpent ?? old.CoinSpent, Kills = fresh.Kills ?? old.Kills,
            Time = fresh.Time ?? old.Time, StartTime = fresh.StartTime ?? old.StartTime,
            Difficulty = fresh.Difficulty.Length > 0 ? fresh.Difficulty : old.Difficulty,
            VersionId = fresh.VersionId.Length > 0 ? fresh.VersionId : old.VersionId,
            Covenants = RefreshList(old.Covenants, fresh.Covenants, (a, b) => a.Id == b.Id,
                (a, b) => b with { Layer = b.Layer ?? a.Layer }),
            Bosses = bosses, BossesRecorded = fresh.BossesRecorded || old.BossesRecorded
        };
    }

    private void MergeHistory(MatchRecord[] records, string[] deletedSklandIds)
    {
        lock (_historyGate)
        {
            _deletedSklandIds.UnionWith(deletedSklandIds);
            _history.RemoveAll(r => r.Skland is { } skland && _deletedSklandIds.Contains(skland.Id));
            foreach (var record in records)
            {
                if (record.Skland is { } skland && _deletedSklandIds.Contains(skland.Id)) continue;
                int index = _history.FindIndex(r => r.Id == record.Id
                    || record.Skland is not null && r.Skland?.Id == record.Skland.Id);
                if (index < 0) _history.Add(record);
                else
                {
                    var local = _history[index];
                    var merged = local.Skland is not null && record.Skland is not null && local.Skland.Id == record.Skland.Id
                        ? Refresh(record.Skland, local.Skland) : local.Skland ?? record.Skland;
                    _history[index] = local with { Local = local.Local ?? record.Local, Skland = merged };
                }
            }
            SaveHistory();
        }
    }
}
