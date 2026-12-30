using System.Text.Json;
using ASPAssistant.Core.Models;

namespace StrongholdAssistant.Host;

public sealed partial class HostApi
{
    private string _boardViewJson = "null";
    private sealed record BossBoardQuery(string BossId, string MapId, bool Solo, int Round);

    private BoardView? BossBoard(BossBoardQuery query) =>
        WithMapCells(_boardRouteStore.BossView(query.BossId, query.MapId, query.Solo, query.Round));

    public BoardView? Board()
    {
        var match = Match;
        bool live = LiveMatchSource;
        // 旁路未报布局时仍可按开局地图画路线，不借用截图回合和镜头侧别。
        var map = live ? match.Replay?.MapId : Field?.MapId ?? match.Replay?.MapId;
        var round = live ? match.Replay?.Round : match.Economy?.Round ?? match.Replay?.Round;
        var side = Settings.Routes.Side == "auto" ? (live ? null : _boardPlayerSide) : Settings.Routes.Side;
        var board = _boardRouteStore.View(map, round, match.Solo, match.BossId, match.Mode?.Id, side);
        return WithMapCells(board);
    }

    private BoardView? WithMapCells(BoardView? board) =>
        board is null ? null : board with { Cells = _placementAdapter.GetCells(board.MapId, board.BossRound) };

    private void PublishBoardView()
    {
        var board = Board();
        string json = JsonSerializer.Serialize(board, JsonOptions);
        if (json == _boardViewJson) return;
        _boardViewJson = json;
        Changed?.Invoke("board", board!);
    }
}
