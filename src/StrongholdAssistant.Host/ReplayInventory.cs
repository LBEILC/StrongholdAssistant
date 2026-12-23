using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StrongholdAssistant.Host;

// 内置旁路与离线预览共用。字段缺失或未确认时为 null，已确认的空列表、零值和关闭状态原样保留。
internal sealed record ReplayTable(long MatchId, long Sequence, int? Round, ReplayBoardUnit[]? Board,
    ReplayBench? Bench, ReplayShop? Shop);

internal record ReplayPiece
{
    public required string ChessId { get; init; }
    public required bool Elite { get; init; }
}

internal abstract record ReplayUnit : ReplayPiece
{
    public required string? CharId { get; init; }
    public required int? Tier { get; init; }
    public required ReplayPiece[] Equipment { get; init; }
    public required string Zone { get; init; }
    public required int Row { get; init; }
}

internal sealed record ReplayBoardUnit : ReplayUnit
{
    public required int Col { get; init; }
    public required string? Facing { get; init; }
}

internal sealed record ReplayBenchUnit : ReplayUnit
{
    public required int? Col { get; init; }
}

internal sealed record ReplayBenchItem : ReplayPiece
{
    public required int? Col { get; init; }
}

internal sealed record ReplayBench(ReplayBenchUnit[] Units, ReplayBenchItem[] Items);

[JsonConverter(typeof(ReplayShop.Converter))]
internal abstract record ReplayShop
{
    public required string State { get; init; }

    internal sealed class Converter() : ReplayVariant<ReplayShop>("state", tag => tag switch
    {
        "open" or "choice" => typeof(ReplayStockedShop), "closed" => typeof(ReplayClosedShop), _ => null
    });
}

internal sealed record ReplayClosedShop : ReplayShop;

internal sealed record ReplayStockedShop : ReplayShop
{
    public required int Money { get; init; }
    public required int Level { get; init; }
    public required int? UpgradeCost { get; init; }
    public required ReplayOffer[] Offers { get; init; }
}

[JsonConverter(typeof(ReplayOffer.Converter))]
internal abstract record ReplayOffer : ReplayPiece
{
    public required string Kind { get; init; }
    public required int Slot { get; init; }
    public required int Price { get; init; }
    public required bool Locked { get; init; }

    internal sealed class Converter() : ReplayVariant<ReplayOffer>("kind", tag => tag switch
    {
        "char" => typeof(ReplayOperatorOffer), "item" => typeof(ReplayItemOffer), _ => null
    });
}

internal sealed record ReplayItemOffer : ReplayOffer;

internal sealed record ReplayOperatorOffer : ReplayOffer
{
    public required string? CharId { get; init; }
    public required int? Tier { get; init; }
}

// 业务 JSON 中 kind 不一定是首个属性，按判别字段选择具体类型，再由同一套严格规则检查成员。
internal abstract class ReplayVariant<T>(string key, Func<string?, Type?> variant) : JsonConverter<T>
{
    public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var obj = doc.RootElement;
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var tag)
            || tag.ValueKind != JsonValueKind.String || variant(tag.GetString()) is not { } concrete)
            throw new JsonException();
        return (T?)obj.Deserialize(concrete, options);
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, value!.GetType(), options);
}

public sealed partial class HostApi
{
    private static bool ValidInventory(ReplayBoardUnit[]? board, ReplayBench? bench, ReplayShop? shop)
    {
        static bool Piece(ReplayPiece piece, bool item)
        {
            if (piece?.ChessId is not { } id) return false;
            return Regex.IsMatch(id, item ? @"\Achess_item_[1-6]_[0-9]{2}_e_[ab]\z" :
                @"\Achess_char_[1-6]_(?:[0-9]{2}|diy[1-6])_[ab]\z") && piece.Elite == (id[^1] == 'b');
        }

        static bool Operator(ReplayPiece piece, string? charId, int? tier) =>
            Piece(piece, false) && (tier == null || tier == piece.ChessId["chess_char_".Length] - '0')
            && (charId == null || Regex.IsMatch(charId, @"\Achar_[0-9]+_[a-z0-9]+\z"));

        static bool Unit(ReplayUnit unit) => unit != null && Operator(unit, unit.CharId, unit.Tier)
            && unit.Equipment is { Length: <= 2 } && unit.Equipment.All(e => Piece(e, true));

        if (board != null)
        {
            var cells = new HashSet<(int, int)>();
            foreach (var u in board)
                if (!Unit(u) || u.Zone != "board" || u.Col is < 0 or > 6 || u.Row is < 0 or > 3
                    || u.Facing is not (null or "up" or "right" or "down" or "left") || !cells.Add((u.Col, u.Row)))
                    return false;
        }

        if (bench != null)
        {
            if (bench.Units == null || bench.Items == null) return false;
            // 两行独立编号。超出可见区域的列未知，不占用任何已知位置。
            var columns = new HashSet<int>();
            foreach (var u in bench.Units)
                if (!Unit(u) || u.Zone != "bench" || u.Row != 0 || u.Col is < 1 or > 10
                    || u.Col is int col && !columns.Add(col)) return false;
            columns.Clear();
            foreach (var item in bench.Items)
                if (!Piece(item, true) || item.Col is < 0 or > 6 || item.Col is int col && !columns.Add(col)) return false;
        }

        if (shop is not ReplayStockedShop stock) return true;
        if (stock.Money < 0 || stock.Level is < 1 or > 6 || stock.UpgradeCost < 0
            || stock.Level == 6 && stock.UpgradeCost != null || stock.Offers == null) return false;
        var slots = new HashSet<int>();
        foreach (var offer in stock.Offers)
        {
            if (offer == null || offer.Slot is < 0 or > 5 || !slots.Add(offer.Slot) || offer.Price < 0) return false;
            if (offer is ReplayOperatorOffer op ? !Operator(op, op.CharId, op.Tier) : !Piece(offer, true)) return false;
        }
        return (stock.State == "choice") == (stock.Offers.Length == 3 && stock.Offers.All(o => o.Price == 0));
    }
}
