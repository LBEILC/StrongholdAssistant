import type { BoardView, ReplayTable } from '../api/types'
import boardData from './board.json'
import bossBoards from './boss-boards.json'

// 原型和组件中心共用的合成场景。只给明确的本席信息，地形与产品一样走 board()。
export const replayCases = ['table', 'choice', 'overflow', 'missing'] as const

export function replaySample(scene: string): { table: ReplayTable; terrain: BoardView | null } {
  const table: ReplayTable = { matchId: 1, sequence: 1, round: null, board: null, bench: null, shop: null }
  if (scene === 'missing') return { table, terrain: null }

  const mizuki = { chessId: 'chess_char_4_11_a', charId: 'char_437_mizuki', tier: 4, elite: false }
  const skadi = { chessId: 'chess_char_3_11_b', charId: 'char_263_skadi', tier: 3, elite: true }
  const leto = { chessId: 'chess_char_1_16_a', charId: 'char_194_leto', tier: 1, elite: false }
  const blade = { chessId: 'chess_item_3_14_e_b', elite: true }
  const hammer = { chessId: 'chess_item_1_01_e_a', elite: false }
  const board = (round: number, bossRound: boolean): BoardView => ({
    mapId: 'm05', round, bossRound, solo: false, side: null, routes: [], bossSpots: [],
    walkable: boardData.m05.walkable, bossWalkable: bossBoards.boards.m05.bossWalkable,
    cells: bossRound ? bossBoards.boards.m05.cells : boardData.m05.cells,
  })

  if (scene === 'choice') {
    table.round = 5
    table.board = []
    table.bench = { units: [], items: [] }
    table.shop = {
      state: 'choice', money: 3, level: 3, upgradeCost: 11,
      offers: [leto, mizuki, { ...skadi, elite: false, chessId: 'chess_char_3_11_a' }].map((op, slot) =>
        ({ ...op, kind: 'char', slot, price: 0, locked: false })),
    }
    return { table, terrain: board(table.round, false) }
  }
  if (scene === 'overflow') {
    table.round = 10
    table.board = [{ ...skadi, charId: null, zone: 'board', col: 3, row: 1, facing: 'right', equipment: [blade] }]
    table.bench = {
      units: Array.from({ length: 11 }, (_, i) => ({
        ...[mizuki, leto, skadi][i % 3], charId: null, zone: 'bench', col: i < 10 ? i + 1 : null, row: 0, equipment: [],
      })),
      items: [{ ...hammer, col: 1 }],
    }
    table.shop = { state: 'closed' }
    return { table, terrain: null }
  }

  table.round = 14
  table.board = [
    { ...skadi, zone: 'board', col: 5, row: 0, facing: 'right', equipment: [blade, hammer] },
    { ...leto, zone: 'board', col: 5, row: 1, facing: 'up', equipment: [] },
    { ...mizuki, zone: 'board', col: 5, row: 2, facing: 'left', equipment: [] },
  ]
  table.bench = {
    units: [{ ...mizuki, zone: 'bench', col: 2, row: 0, equipment: [] }],
    items: [{ ...hammer, col: 3 }],
  }
  table.shop = {
    state: 'open', money: 0, level: 5, upgradeCost: 8,
    offers: [
      { ...leto, kind: 'char', slot: 0, price: 2, locked: true },
      { ...mizuki, kind: 'char', slot: 2, price: 3, locked: false },
      { ...hammer, kind: 'item', slot: 5, price: 1, locked: false },
    ],
  }
  return { table, terrain: board(table.round, true) }
}
