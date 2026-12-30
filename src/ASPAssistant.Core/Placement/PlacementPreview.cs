using ASPAssistant.Core.Models;

namespace ASPAssistant.Core.Placement;

public sealed record PlacementEdit(FieldCell From, FieldCell To, string? Facing);
public sealed record PlacementPreview(PlacementOutcome? Outcome, string[] Assumptions, string? Error)
{
    public static PlacementPreview Failed(string error) => new(null, [], error);
}

internal sealed record PlacementScene(GarrisonMap Map, IReadOnlyList<PlacementCandidate> Pool,
    IReadOnlyDictionary<string, PlacementUnit> Origins, PlacementOptions Options,
    FieldCell[] FixedCells, string[] Assumptions, int? MissingLayers);

public sealed partial class PlacementAdapter
{
    private static Facing? ParseFacing(string? value) => value switch
    {
        "up" => Facing.Up, "right" => Facing.Right, "down" => Facing.Down, "left" => Facing.Left,
        _ => null
    };

    public PlacementPreview Preview(PlacementResult plan, IReadOnlyList<PlacementEdit> moves,
        CancellationToken cancel = default)
    {
        if (plan.Scene is not { } scene) return PlacementPreview.Failed("当前棋盘不可用");
        var edits = new Dictionary<FieldCell, PlacementEdit>();
        foreach (var move in moves)
        {
            if (!edits.TryAdd(move.From, move)) return PlacementPreview.Failed("同一格的干员不能重复移动");
            if (move.Facing != null && (ParseFacing(move.Facing) == null || move.To.Zone != "board"))
                return PlacementPreview.Failed("朝向无效");
        }
        return EvaluateLayout(scene, edits, cancel);
    }

    // 现场和推演都只评估一次。按现场原格找副本，所有移动同时生效，允许互换和环移。
    private PlacementPreview EvaluateLayout(PlacementScene scene, Dictionary<FieldCell, PlacementEdit>? edits,
        CancellationToken cancel)
    {
        var occupied = scene.FixedCells.ToHashSet();
        var placement = new Dictionary<string, (BoardCell Cell, Facing Facing)>();
        var pins = new Dictionary<string, PlacementPin>();
        foreach (var candidate in scene.Pool)
        {
            var unit = scene.Origins[candidate.Key];
            var to = unit.Cell;
            var facing = ParseFacing(unit.Facing);
            if (edits != null && edits.Remove(unit.Cell, out var move))
            {
                to = move.To;
                // 省略这名干员才沿用现场。显式 null 表示重新挑选朝向。
                facing = ParseFacing(move.Facing);
            }
            var cell = new BoardCell(to.Col, to.Row);
            if (edits != null)
            {
                if (!occupied.Add(to)) return PlacementPreview.Failed("目标格已被占用");
                if (to.Zone == "bench" && (to.Row != 0 || to.Col is < 1 or > 10))
                    return PlacementPreview.Failed("整备区格位无效");
                if (to.Zone != "bench" && (to.Zone != "board" ||
                    !GarrisonMap.CanDeploy(scene.Map.At(cell), candidate.Profile!.IsMelee)))
                    return PlacementPreview.Failed("该干员不能部署在这里");
            }
            if (to.Zone == "bench") continue;
            placement[candidate.Key] = (cell, facing ?? Facing.Right);
            if (facing is { } fixedFacing) pins[candidate.Key] = new(cell, fixedFacing);
        }
        if (edits is { Count: > 0 }) return PlacementPreview.Failed("原格没有可推演的干员");
        // 未识别的场上干员仍占名额，可调动人数只计入原本能参与计算的副本。
        if (placement.Count > scene.Options.Start!.Count) return PlacementPreview.Failed("超过当前上阵人数");
        if (edits != null && placement.Count == 0) return PlacementPreview.Failed("场上没有可推演的干员");

        cancel.ThrowIfCancellationRequested();
        bool optimise = pins.Count < placement.Count;
        var plan = _planner.Evaluate(scene.Map, scene.Pool, placement, scene.Options with { Pins = pins },
            optimiseFacing: optimise, cancel: cancel);
        var assumptions = scene.Assumptions.ToList();
        // 已有层数只影响战斗加成，缺失的本回合增量不补零。
        if (edits != null && scene.MissingLayers != 0) assumptions.Add("没读到的盟约层数未计入加成");
        else if (scene.MissingLayers is null) assumptions.Add("盟约层数按 0 算");
        else if (scene.MissingLayers > 0) assumptions.Add($"{scene.MissingLayers} 个盟约层数没读到，按 0 算");
        if (optimise) assumptions.Add(edits != null ? "自动朝向按最好的算"
            : pins.Count == 0 ? "现在的朝向按最好的算" : "没读到的朝向按最好的算");
        var outcome = Outcome(plan);
        return new(outcome, assumptions.ToArray(), outcome == null ? "本回合没有可用的模拟结果" : null);
    }
}
