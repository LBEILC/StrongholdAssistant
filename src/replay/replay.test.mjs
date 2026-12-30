import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { test } from 'node:test'
import upstream from './upstream.json' with { type: 'json' }
import { SourceBridge } from './bridge.mts'
import { replay } from './replay.mjs'

const refs = process.env.SA_REPLAY_REFS ?? resolve(import.meta.dirname, '../../docs/research/refs/arknights-live-028')
function fixture(name) {
  const path = 'scripts/fixtures/records/fixture-' + name + '.jsonl'
  const bytes = readFileSync(resolve(refs, path.replaceAll('/', '_')))
  assert.equal(createHash('sha256').update(bytes).digest('hex'), upstream.files[path])
  return bytes.toString('utf8').trim().split(/\r?\n/)
}

// 样本、总帧数、模式、地图、赛前组数、正式禁用首项、首次可见敌人、末回合层数与本席伤害。
const cases = [
  ['v3_1-multi-early-stop', 172, 'multi_abyss', '06', 0, 'victoria', '寻险水手', 'lethania', 0, null],
  ['v3_1-multi-full', 5367, 'multi_abyss', '06', 0, 'yan', '萨卡兹子裔工匠', 'egir', 460, 1887766],
  ['v3_1-multi-no300', 3794, null, null, 0, null, '俗心', 'raid', 500, 14230599],
  ['v3_1_1-multi-full', 6621, 'multi_abyss', '05', 1, 'sargon', '普通囚犯', 'egir', 325, 12779185],
  ['v3_1_1-single-early-stop', 76, 'single_18', '04', 2, 'yan', '宿主士兵', 'siracusa', 3, null],
  ['v3_1_1-single-full', 4299, 'single_17', '02', 2, 'sargon', '变异沙地兽', 'ursus', 376, 7731221],
]

for (const [name, frames, mode, map, options, ban, enemy, id, layers, damage] of cases) {
  test(name, () => {
    const lines = fixture(name)
    let last, firstWave, firstRound, firstBan, firstOptions, reported
    for (const s of replay(lines)) {
      const f = s.fields
      if (f.banOptions.valid) firstOptions ??= s
      if (f.bans.valid) firstBan ??= s
      if (f.enemies.valid) firstWave ??= s
      if (f.damage.confirmation === 'reported') reported ??= s
      if (s.round !== null) firstRound ??= s.round
      assert.equal(s.matchId, 1)
      if (s.sequence) assert.equal(s.eventTime, JSON.parse(lines[s.sequence]).t)
      if (last?.round !== s.round) {
        assert.equal(f.damage.valid, false)
        if (s.round === 3 || s.round === 12 && !mode) assert.equal(f.enemies.valid, false)
      }
      if (damage === null) assert.equal(f.damage.value, null)
      last = s
    }
    assert.equal(last.sequence, frames)
    assert.equal(last.gameVersion, name.split('-')[0].toUpperCase())
    assert.equal(firstRound, mode ? 1 : 12)
    assert.equal(last.round, damage === null ? 2 : 15)
    const f = last.fields
    assert.equal(firstOptions?.fields.banOptions.value.length ?? 0, options)
    if (firstOptions) {
      assert.equal(JSON.parse(lines[firstOptions.sequence]).msg, 802)
      assert.equal(firstOptions.fields.bans.valid, false)
    }
    if (mode) {
      assert.deepEqual(f.opening.value, { modeId: 'mode_' + mode, mapId: 'act3autochess_m' + map })
      assert.equal(JSON.parse(lines[firstBan.sequence]).msg, 300)
      assert.equal(f.bans.source, 'passive')
      assert.equal(f.bans.confirmation, 'server')
      assert.equal(f.bans.value.length, 10)
      assert.equal(f.bans.value[0], ban)
    } else {
      assert.equal(firstBan, undefined)
      assert.equal(f.opening.source, 'unknown')
      assert.equal(f.bans.value, null)
    }
    assert.equal(firstWave.round, mode ? 1 : 13)
    assert.equal(JSON.parse(lines[firstWave.sequence]).msg, 302)
    assert.equal(firstWave.fields.enemies.value.items[1].name, enemy)
    assert.equal(f.layers.confirmation, 'server')
    assert.equal(f.layers.value.find(c => c.id === id).layers, layers)
    assert.equal(f.damage.value, damage)
    assert.equal(f.damage.confirmation, damage === null ? 'unknown' : mode === 'single_17' ? 'reported' : 'server')
    if (damage !== null) assert.equal(JSON.parse(lines[reported.sequence]).msg, 341)
  })
}

test('版本未识别时保留帧序并等待，确认版本后才就绪', () => {
  const bridge = new SourceBridge()
  const stream = replay(fixture('v3_1-multi-no300'), bridge)
  stream.next()
  const first = stream.next().value
  assert.equal(first.sequence, 1)
  assert.equal(first.gameVersion, null)
  assert.equal(first.status, 'waiting')
  assert.equal(bridge.snapshot().status, 'waiting')
  for (const field of Object.values(first.fields)) assert.equal(field.valid, false)
  for (const s of stream) {
    if (s.gameVersion) {
      assert.equal(s.sequence, 257)
      assert.equal(s.status, 'ready')
      assert.equal(s.mode, 'passive')
      return
    }
    assert.equal(s.status, 'waiting')
  }
  assert.fail('未确认版本')
})

test('同一输入流换局和切源后丢弃旧回放', () => {
  const a = fixture('v3_1_1-single-full')
  const b = fixture('v3_1-multi-no300')
  const bridge = new SourceBridge()
  const stream = replay([...a, ...b.slice(0, 2)], bridge)
  let last
  for (const s of stream) {
    if (s.matchId === 2 && last.matchId === 1) {
      assert.equal(last.fields.damage.value, 7731221)
      for (const field of Object.values(s.fields)) assert.equal(field.source, 'unknown')
    }
    last = s
  }
  assert.equal(last.matchId, 2)
  assert.equal(last.fields.bans.valid, false)
  const pending = replay(a, bridge)
  pending.next()
  bridge.select('screenshot')
  bridge.select('passive')
  assert.equal(pending.next().done, true)
  assert.equal(bridge.snapshot().status, 'waiting')
})

test('重复开局、客户端请求、旧回合迟到与同一记录头下重开', () => {
  const lines = fixture('v3_1_1-single-early-stop')
  const byMsg = msg => lines.filter(line => JSON.parse(line).msg === msg)
  const [start] = byMsg(300)
  const [request] = byMsg(317)
  const [r1, , r2] = byMsg(302)
  const restart = JSON.stringify({ ...JSON.parse(start), t: JSON.parse(r2).t + 1 })
  const [, opening, buy, , current, next] = [...replay([lines[0], start, start, request, r1, r2, r1, restart])]
  assert.equal(buy.matchId, 1)
  assert.deepEqual(buy.fields, opening.fields)
  assert.equal(current.round, 2)
  assert.equal(next.matchId, 2)
  assert.equal(next.round, null)
  assert.equal(next.fields.layers.valid, false)
  assert.equal(next.fields.enemies.valid, false)
})

test('匿名标记、席位、未知版本及损坏输入在边界处理', () => {
  const [header, room] = fixture('v3_1_1-single-early-stop')
  const edit = patch => JSON.stringify({ ...JSON.parse(header), ...patch })
  const bridge = new SourceBridge()
  for (const invalid of [edit({ privacy: null }), edit({ seat: 0 })]) {
    const [s] = replay([invalid], bridge)
    assert.equal(s.status, 'invalid')
    assert.equal(s.errorLine, 1)
  }
  const [incompatible] = replay([edit({ gameVersion: 'future' }), room], bridge)
  assert.equal(incompatible.status, 'incompatible')
  const broken = [...replay([header, room, '错误输入'], bridge)].at(-1)
  assert.equal(broken.errorLine, 3)
  assert.equal(bridge.snapshot().status, 'invalid')
  assert.equal(bridge.mode, 'passive')
  assert.equal(bridge.snapshot().fields.banOptions.valid, false)
})

// 只比较业务快照。序号沿用固定样本的到达顺序，不从同一解析器计算预期值。
function tables(name, ...sequences) {
  const result = {}
  for (const s of replay(fixture(name))) {
    if (sequences.includes(s.sequence)) {
      const { board, bench, shop } = s.fields
      result[s.sequence] = { board, bench, shop }
    }
    if (s.sequence === sequences.at(-1)) break
  }
  return result
}

const unknown = { source: 'unknown', valid: false, confirmation: 'unknown', value: null }
const server = value => ({ source: 'passive', valid: true, confirmation: 'server', value })
const emptyBench = { units: [], items: [] }

test('单人早退：缺布局、空布局、购买与部署回执、关闭和下一轮补货', () => {
  const t = tables('v3_1_1-single-early-stop', 6, 13, 23, 24, 28, 33, 34, 36, 40, 76)
  assert.deepEqual(t[6], { board: unknown, bench: unknown, shop: unknown })
  assert.deepEqual(t[13].board, server([]))
  assert.deepEqual(t[13].bench, server(emptyBench))
  const first = { chessId: 'chess_char_1_18_a', charId: 'char_140_whitew', elite: false, tier: 1 }
  assert.deepEqual(t[13].shop.value.offers[0], { ...first, slot: 0, kind: 'char', price: 2, locked: false })
  assert.equal(t[13].shop.value.money, 4)
  assert.deepEqual(t[23], t[13])
  assert.equal(t[24].shop.value.money, 2)
  assert.deepEqual(t[24].shop.value.offers.map(o => o.slot), [1, 2, 3])
  assert.deepEqual(t[24].bench, server({
    units: [{ ...first, zone: 'bench', col: 1, row: 0, equipment: [] }], items: [],
  }))
  assert.equal(t[28].shop.value.money, 0)
  assert.deepEqual(t[33], t[28])
  assert.deepEqual(t[34].board, server([
    { ...first, zone: 'board', col: 4, row: 2, facing: 'right', equipment: [] },
  ]))
  assert.equal(t[34].bench.value.units[0].col, 2)
  assert.deepEqual(t[36].bench, server(emptyBench))
  assert.deepEqual(t[40].shop, server({ state: 'closed' }))
  assert.deepEqual(t[40].board, t[36].board)
  assert.equal(t[76].shop.value.state, 'open')
  assert.equal(t[76].shop.value.money, 5)
  assert.equal(t[76].shop.value.upgradeCost, 4)
})

test('多人早退：只读本席，停录保留末次站位、物品和剩余卡位', () => {
  const { 172: t } = tables('v3_1-multi-early-stop', 172)
  assert.deepEqual(t.board.value.map(u => [u.chessId, u.col, u.row]), [
    ['chess_char_1_19_a', 5, 2], ['chess_char_1_09_a', 4, 3],
    ['chess_char_1_06_a', 5, 3], ['chess_char_1_06_a', 6, 3],
  ])
  assert.deepEqual(t.bench.value.items, [{ chessId: 'chess_item_1_03_e_a', elite: false, col: 0 }])
  assert.deepEqual(t.shop.value.offers.map(o => [o.slot, o.chessId]), [[2, 'chess_char_1_11_a']])
})

test('多人观战：升本和冻结等待服务端同步，队友快照和布局不覆盖本席', () => {
  const t = tables('v3_1_1-multi-full', 102, 103, 104, 109, 116, 127, 128, 129, 130, 132, 169)
  assert.deepEqual(t[103], t[102])
  const economy = i => {
    const { money, level, upgradeCost } = t[i].shop.value
    return [money, level, upgradeCost]
  }
  assert.deepEqual(economy(102), [4, 1, 4])
  assert.deepEqual(economy(104), [0, 2, 8])
  assert.deepEqual(t[109], t[104])
  assert.deepEqual(t[116].board.value.map(u => [u.col, u.row]), [[4, 3], [6, 3]])
  for (const i of [127, 128, 129, 130]) assert.deepEqual(t[i], t[116])
  assert.deepEqual(t[130].shop.value.offers.map(o => o.locked), [false, false, false])
  assert.deepEqual(t[132].shop.value.offers.map(o => o.locked), [true, true, true])
  assert.deepEqual(t[169].shop, unknown)
})

test('中途接入：协防不展示旧货架，缺编队池保留棋子键，卖出和刷新均等同步', () => {
  const t = tables('v3_1-multi-no300', 256, 257, 293, 302, 303, 311, 312, 313, 315)
  assert.deepEqual(t[256], { board: unknown, bench: unknown, shop: unknown })
  assert.deepEqual(t[257].shop, server({ state: 'closed' }))
  assert.deepEqual(t[257].board.value[1], {
    chessId: 'chess_char_3_12_b', elite: true, charId: null, tier: 3,
    zone: 'board', col: 3, row: 1, facing: 'down',
    equipment: [{ chessId: 'chess_item_4_08_e_a', elite: false }],
  })
  assert.deepEqual(t[257].board.value.slice(-3).map(u => [u.col, u.facing]), [[0, 'up'], [2, 'up'], [6, 'right']])
  assert.equal(t[257].bench.value.units.at(-1).col, 10)
  assert.deepEqual(t[302], t[293])
  assert.deepEqual(t[311], t[303])
  assert.deepEqual(t[313], t[312])
  assert.deepEqual([293, 303, 312, 315].map(i => t[i].shop.value.money), [13, 9, 10, 9])
  assert.deepEqual([293, 303, 312].map(i => t[i].bench.value.units.length), [7, 8, 7])
  assert.equal(t[315].shop.value.offers[0].chessId, 'chess_char_3_27_a')
  assert.equal(t[315].shop.value.offers[0].charId, null)
})

test('单人全程：首行朝向、同名干员配装、合成精锐、免费三选一和恢复', () => {
  const t = tables('v3_1_1-single-full', 44, 355, 358, 359, 466, 473, 474)
  assert.deepEqual(t[44].board.value.map(u => [u.col, u.row, u.facing]), [[5, 0, 'down'], [4, 1, 'right']])
  const item = { chessId: 'chess_item_1_01_e_a', elite: false }
  assert.deepEqual(t[355].bench.value.items, [{ ...item, col: 0 }])
  assert.deepEqual(t[358], t[355])
  assert.deepEqual(t[359].bench.value.items, [])
  assert.deepEqual(t[359].board.value.slice(0, 2).map(u => [u.charId, u.equipment]),
    [['char_194_leto', []], ['char_194_leto', [item]]])
  assert.equal(t[466].board.value[1].elite, true)
  assert.deepEqual(t[466].bench.value.items, [{ ...item, col: 0 }])
  assert.equal(t[466].shop.value.state, 'choice')
  assert.deepEqual(t[466].shop.value.offers.map(o => o.price), [0, 0, 0])
  assert.deepEqual(t[473], t[466])
  assert.equal(t[474].shop.value.state, 'open')
  assert.equal(t[474].shop.value.money, 3)
})

test('城区第十四回合保留首领场地新增的三格，不按普通地图过滤', () => {
  const { 3078: s } = tables('v3_1_1-multi-full', 3078)
  const extra = s.board.value.filter(u => u.col === 5 && u.row < 3)
  assert.deepEqual(extra.map(u => [u.row, u.chessId]), [
    [0, 'chess_char_6_04_b'], [1, 'chess_char_5_10_a'], [2, 'chess_char_4_11_a'],
  ])
})

test('多人全程：十格之外的位置未知，满级不显示升级费', () => {
  const { 3116: t } = tables('v3_1-multi-full', 3116)
  assert.deepEqual(t.bench.value.units.map(u => u.col), [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, null])
  assert.equal(t.board.value[2].facing, 'left')
  assert.equal(t.shop.value.level, 6)
  assert.equal(t.shop.value.upgradeCost, null)
})

test('换回合丢弃未确认布阵和旧购买，换局、切源清空全部本席字段', () => {
  const lines = fixture('v3_1_1-single-early-stop')
  const bridge = new SourceBridge()
  const stream = replay([...lines.slice(0, 34), lines[65], lines[34], lines[24], lines[0]], bridge)
  const [, next, late, restart] = [...stream].slice(-4)
  assert.equal(next.round, 2)
  assert.deepEqual(late.fields.board, next.fields.board)
  assert.deepEqual(late.fields.bench, next.fields.bench)
  assert.equal(late.fields.shop.value.money, 5)
  assert.equal(restart.matchId, 2)
  const pending = replay(lines, bridge)
  for (const s of pending) {
    if (!s.fields.board.value?.length) continue
    bridge.select('screenshot')
    for (const key of ['board', 'bench', 'shop']) {
      assert.deepEqual(restart.fields[key], unknown)
      assert.deepEqual(bridge.snapshot().fields[key], unknown)
    }
    assert.equal(pending.next().done, true)
    return
  }
  assert.fail('未到达本席部署快照')
})
