using System.Text.Json;
using System.Text.Json.Serialization;

namespace StrongholdAssistant.Host;

// 宿主只管理标识和时间，正文、挂载对象及共享状态原样往返。
public sealed record MyTip(string Id, string CreatedAt, string UpdatedAt)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement> Fields { get; init; } = [];
}

public sealed partial class HostApi
{
    private readonly object _tipsGate = new();
    private string TipsPath => Path.Combine(DataDirectory, "tips.json");

    private MyTip[] ReadTips() => File.Exists(TipsPath)
        ? JsonSerializer.Deserialize<MyTip[]>(File.ReadAllText(TipsPath), JsonOptions)!
        : [];

    private static MyTip[] NewestTips(IEnumerable<MyTip> tips) =>
        tips.OrderByDescending(t => DateTimeOffset.Parse(t.UpdatedAt)).ToArray();

    public MyTip[] Tips()
    {
        lock (_tipsGate) return NewestTips(ReadTips());
    }

    private void WriteTips(MyTip[] tips)
    {
        Directory.CreateDirectory(DataDirectory);
        File.WriteAllText(TipsPath + ".tmp", JsonSerializer.Serialize(tips, JsonOptions));
        File.Move(TipsPath + ".tmp", TipsPath, true);
    }

    public MyTip SaveTip(MyTip input)
    {
        lock (_tipsGate)
        {
            var existing = ReadTips().ToDictionary(t => t.Id);
            var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            var saved = input.Id == "" ? input with { Id = Guid.NewGuid().ToString("N"), CreatedAt = now, UpdatedAt = now }
                : existing.TryGetValue(input.Id, out var old) ? input with { CreatedAt = old.CreatedAt, UpdatedAt = now }
                : throw new ArgumentException("要保存的错题本条目不存在。");
            existing[saved.Id] = saved;
            WriteTips(existing.Values.ToArray());
            return saved;
        }
    }

    public MyTip[] PutTips(MyTip[] tips, string[] removed, bool replace = false)
    {
        lock (_tipsGate)
        {
            var existing = replace ? new Dictionary<string, MyTip>() : ReadTips().ToDictionary(t => t.Id);
            foreach (var tip in tips) existing[tip.Id] = tip;
            foreach (var id in removed) existing.Remove(id);
            var result = NewestTips(existing.Values);
            WriteTips(result);
            return result;
        }
    }
}
