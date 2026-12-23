using System.Text.Json;
using ASPAssistant.Core.Data;

namespace ASPAssistant.Core.Control;

// 执行器串行预留配额；先落盘再输入，中途关掉宿主也不能重新获得额度。
internal sealed class ControlBudget(string? directory = null)
{
    internal const int RoundLimit = 60, MatchLimit = 360;
    private sealed record Counts(int? Round, int RoundCount, int Total);
    private readonly string? _file = directory == null ? null : Path.Combine(directory, "limits.json");
    private Counts? _counts;
    private string? _match;

    private Counts Read()
    {
        if (_file == null || !File.Exists(_file)) return new(null, 0, 0);
        try
        {
            var saved = JsonSerializer.Deserialize<Counts>(File.ReadAllText(_file));
            if (saved is { Total: >= 0 and <= MatchLimit, RoundCount: >= 0 and <= RoundLimit } && saved.Total >= saved.RoundCount) return saved;
        }
        catch (JsonException) { /* 计数损坏时等确认的新开局。 */ }
        return new(null, RoundLimit, MatchLimit);
    }

    public string? Reserve(string? match, int? round, bool confirmedOpening = false)
    {
        var counts = _counts ??= Read();
        // 宿主重启后会重新分配历史记录 ID；首次接入只有确实看见开局才能清零。
        if (match != null && match != _match && confirmedOpening)
            counts = new(null, 0, 0);
        if (match != null) _match = match;
        if (round != null && (counts.Round == null || round > counts.Round))
            counts = counts with { Round = round, RoundCount = counts.Round == null ? counts.RoundCount : 0 };
        if (counts.Total >= MatchLimit) return $"本局已达到 {MatchLimit} 个动作。";
        if (counts.RoundCount >= RoundLimit) return $"本休整期已达到 {RoundLimit} 个动作。";
        counts = counts with { Total = counts.Total + 1, RoundCount = counts.RoundCount + 1 };
        if (_file != null) UserJsonFile.Write(_file, JsonSerializer.Serialize(counts));
        _counts = counts;
        return null;
    }
}
