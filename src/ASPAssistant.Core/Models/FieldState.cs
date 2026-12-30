namespace ASPAssistant.Core.Models;

public sealed record FieldCell(string Zone, int Col, int Row);
public sealed record FieldBenchItem(int Col, string? Name);
public sealed record FieldEquipment(string Name, bool? Elite);
public sealed partial record FieldUnit(string Zone, int Col, int Row, int Tier, string? Operator, string? Source)
{
    public FieldEquipment[]? Equipment { get; init; }
    public string? Facing { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public FieldCell Cell => new(Zone, Col, Row);
}
public sealed record FieldEvent(string At, string Kind, string? Operator, FieldCell? From, FieldCell? To);
public sealed record FieldSummon(string Zone, int Col, int Row, string Name, string? Owner);
public sealed partial record FieldState(string? MapId, int? Round, string UpdatedAt, FieldUnit[] Units, FieldEvent[] Log)
{
    public FieldBenchItem[]? BenchItems { get; init; }
    public FieldSummon[]? Summons { get; init; }
}

// 缺失的格子代表不可见；明确的 0 才代表空格。拖动期间冻结占用。
public sealed partial record FieldObservation(DateTimeOffset At, bool IsRest, string? MapId, int? Round,
    IReadOnlyDictionary<FieldCell, int> Cells, IReadOnlyDictionary<int, string>? Shop = null,
    int? Money = null, string? DragOperator = null, bool MainScreen = true)
{
    public bool BossRound { get; init; }
    public string? PanelOperator { get; init; }
    public FieldEquipment[]? Equipment { get; init; }
    public FieldBenchItem[]? BenchItems { get; init; }
    public FieldSummon[]? Summons { get; init; }
}
