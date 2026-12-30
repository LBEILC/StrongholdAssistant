namespace StrongholdAssistant.Host;

public sealed partial class HostApi
{
    // 保留被移除的读到项在序列中的位置，恢复时仍能回到原来的相对顺序。
    private readonly List<string> _roundEnemyOrder = [];

    private RoundEnemies RoundEnemiesFor(int round)
    {
        if (Match.RoundEnemies is { } previous && previous.Round == round) return previous;
        _roundEnemyOrder.Clear();
        return new(round, "", []);
    }

    private void InsertRoundEnemyOrder(List<RoundEnemy> enemies, int index, string name)
    {
        int position = index < enemies.Count ? _roundEnemyOrder.IndexOf(enemies[index].Name) : _roundEnemyOrder.Count;
        _roundEnemyOrder.Insert(position, name);
    }

    public MatchInfo SetRoundEnemy(string name, bool present)
    {
        lock (_historyGate)
        {
            if ((Match.Economy?.Round ?? Match.Replay?.Round) is not int round)
                throw new InvalidOperationException("还不知道现在是第几回合，等助手读到回合数再补");
            (name, var id) = _placementAdapter.ResolveEnemy(name);
            if (name.Length == 0) return Match;
            if (ProjectingFrames)
            {
                Match = Match with { RoundEnemies = _sources!.EditEnemy(Match.Replay!, name, id, present) };
                Changed?.Invoke("match", Match);
                return Match;
            }
            var previous = RoundEnemiesFor(round);
            var enemies = previous.Enemies.ToList();
            var removed = previous.Removed.ToList();
            var existing = enemies.Find(e => e.Name == name);
            if (present && existing is null)
            {
                var back = removed.Find(e => e.Name == name);
                if (back is not null)
                {
                    removed.Remove(back);
                    int position = _roundEnemyOrder.IndexOf(name);
                    int insert = enemies.Count(e => _roundEnemyOrder.IndexOf(e.Name) < position);
                    enemies.Insert(insert, back);
                }
                else
                {
                    enemies.Add(new(id, name, "manual"));
                    _roundEnemyOrder.Add(name);
                }
            }
            else if (!present && existing is not null)
            {
                enemies.Remove(existing);
                if (existing.Source == "read") removed.Add(existing);
                else _roundEnemyOrder.Remove(name);
            }
            Match = Match with { RoundEnemies = previous with
                { At = DateTimeOffset.UtcNow.ToString("O"), Enemies = enemies.ToArray(), Removed = removed.ToArray() } };
            Changed?.Invoke("match", Match);
            return Match;
        }
    }

    public RoundEnemyOptions? GetRoundEnemyOptions()
    {
        var match = Match;
        if ((match.Economy?.Round ?? match.Replay?.Round) is not int round) return null;
        var streams = _placementAdapter.RoundStreams(round, match.Mode?.Id, match.Solo, match.EnemyTypes, match.BossId, PlacementVersion(match));
        if (streams.Count == 0) return null;
        return new(round, streams.Select(s => new RoundEnemyGroup(s.Label, s.Weight,
            s.Spawns.GroupBy(e => e.Profile.Name).Select(g => new RoundEnemyOption(
                _placementAdapter.ResolveEnemy(g.Key).Id, g.Key, g.Count())).ToArray())).ToArray());
    }
}
