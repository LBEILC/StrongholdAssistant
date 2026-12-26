import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { test } from 'node:test'
import { runInNewContext } from 'node:vm'
import { replay } from '../replay.mjs'
import { sample } from './fixture.mjs'

const script = readFileSync(new URL('../../../out/embedded/live.js', import.meta.url), 'utf8')
function page() {
  // 仅提供空白页用到的标准 API，隔离 Node 的 Buffer、文件、网络及模块加载器。
  const context = { atob, btoa, TextDecoder }
  assert.equal(runInNewContext(script, context, { contextCodeGeneration: { strings: false, wasm: false } }), true)
  assert.deepEqual(Object.keys(context), ['atob', 'btoa', 'TextDecoder', 'saLive'])
  return (batch, reason) => JSON.parse(JSON.stringify(context.saLive(batch, reason)))
}

// #32 固定使用清单校验的匿名样本。下标从 0 起，不保存原包。
function interruptedRound() {
  const { frames } = sample('v3_1_1-single-full')
  const live = page()
  const before = live(frames.slice(0, 145))
  assert.equal(before.round, 3)
  assert.equal(before.fields.live.value.decision.family, 'bounty')
  const broken = live([{ ...frames[144], data: '!' }])
  assert.equal(broken.status, 'invalid')
  assert.deepEqual(broken.fields, {})
  assert.ok(broken.matchId > before.matchId)
  return { live, before, broken, frames }
}

test('#32 第三回合异常清退后按完整本席同步恢复开局，第四回合只用新读数', () => {
  const { live, before, broken, frames } = interruptedRound()
  const waiting = live(null)
  assert.equal(waiting.status, 'waiting')
  assert.deepEqual(waiting.fields, {})
  const prep = live(frames.slice(145, 159))
  assert.equal(prep.matchId, broken.matchId)
  assert.ok(prep.sequence > waiting.sequence)
  assert.deepEqual(prep.fields.opening, before.fields.opening)
  assert.equal(prep.fields.live.value.decision, undefined)
  assert.equal(prep.fields.live.value.funds.startMoney, undefined)
  assert.equal(prep.fields.shop.value.state, 'open')
  const current = live(frames.slice(159, 449))
  const uninterrupted = page()(frames.slice(0, 449))
  assert.equal(current.round, 4)
  assert.equal(current.fields.board.value.length, 8)
  assert.ok(current.fields.board.value.every(c => c.charId))
  assert.deepEqual(current.fields, uninterrupted.fields)
})

test('#32 宿主传入空载荷时仍需先清退，批中损坏不能越过新开局', () => {
  const { frames } = sample('v3_1_1-single-full')
  const empty = { ...frames[144], data: '' }
  const sync = frames[158]
  for (const tail of [[], [frames.find(f => f.msg === 300)]]) {
    const live = page()
    const before = live(frames.slice(0, 145))
    assert.equal(live([empty, ...tail]).status, 'invalid')
    assert.equal(live(null, 'invalid').status, 'waiting')
    const next = live([sync])
    if (tail.length) assert.deepEqual(next.fields, page()([sync]).fields)
    else assert.deepEqual(next.fields.opening, before.fields.opening)
  }
})

test('#32 分帧异常直接清退，跨回合重建；新 300 与接续帧同毫秒也要开新局', () => {
  const { frames } = sample('v3_1_1-single-full')
  const live = page()
  const first = live(frames.slice(0, 109))
  const cleared = live(null, 'invalid')
  const resumed = live(frames.slice(109, 145))
  assert.equal(resumed.matchId, cleared.matchId)
  assert.ok(resumed.matchId > first.matchId)
  assert.deepEqual(resumed.fields.opening, first.fields.opening)
  const other = sample('v3_1_1-single-early-stop').frames.find(f => f.msg === 300)
  const fresh = live([{ ...other, t: frames[144].t }])
  assert.ok(fresh.matchId > resumed.matchId)
  assert.deepEqual(fresh.fields, page()([other]).fields)
  assert.equal(fresh.fields.opening.value.mapId, 'act3autochess_m04')
  assert.equal(fresh.fields.board.valid, false)
  assert.equal(fresh.fields.shop.valid, false)
  assert.equal(live([frames[108]]), null)
})

test('#32 待核对时收到另一局开局或矛盾的同步，丢弃待恢复信息', () => {
  const { live, frames } = interruptedRound()
  live(null)
  const other = sample('v3_1_1-single-early-stop').frames.find(f => f.msg === 300)
  assert.deepEqual(live([other]).fields, page()([other]).fields)
  const conflict = page()
  conflict(frames.slice(0, 145))
  const sync = frames[158]
  const p = Buffer.from(sync.data, 'base64')
  p[0] = 2
  assert.equal(conflict([{ ...sync, data: p.toString('base64') }]).status, 'invalid')
  conflict(null)
  assert.deepEqual(conflict([sync]).fields, page()([sync]).fields)
})

test('#32 同席同版本未确认接入只给新帧，证据冲突后不能再取旧开局', () => {
  const { live, frames } = interruptedRound()
  live(null)
  const sync = frames[158]
  const p = Buffer.from(sync.data, 'base64')
  // 固定样本首名干员的朝向，其他字段、时间、席位和回合完全相同。
  assert.equal(p[171], 1)
  p[171] = 2
  const changed = { ...sync, data: p.toString('base64') }
  const partial = live([changed])
  assert.equal(partial.status, 'ready')
  assert.deepEqual(partial.fields, page()([changed]).fields)
  assert.equal(partial.fields.opening.valid, false)
  assert.ok(partial.fields.board.value.every(c => c.charId === null))
  assert.equal(live([sync]).fields.opening.valid, false)
})

test('#32 断开、重复清退、超时、迟到或缺段均不可恢复', () => {
  for (const reason of ['disconnected', 'denied', 'clear', 'timeout', 'old', 'partial', 'deadline']) {
    const { live, frames } = interruptedRound()
    live(null, ['disconnected', 'denied'].includes(reason) ? reason : undefined)
    if (reason === 'clear') live(null)
    const sync = { ...frames[158] }
    if (reason === 'timeout') sync.t += 90000
    if (reason === 'old') sync.t = frames[144].t
    const p = Buffer.from(sync.data, 'base64')
    if (reason === 'partial') p.writeUInt16BE(2, 11)
    if (reason === 'deadline') p.writeUInt32BE(0, 7)
    sync.data = p.toString('base64')
    assert.deepEqual(live([sync]).fields, page()([sync]).fields, reason)
  }
})

for (const [name, first] of [
  ['v3_1-multi-early-stop', 5], ['v3_1-multi-full', 4], ['v3_1-multi-no300', 257],
  ['v3_1_1-multi-full', 6], ['v3_1_1-single-early-stop', 6], ['v3_1_1-single-full', 6],
]) {
  test(name + ' 单文件不读记录头，逐帧对照离线业务和去重', () => {
    const { lines, frames } = sample(name)
    const live = page()
    let i = 0, sequence = 0, previous, extra
    for (const expected of replay(lines)) {
      if (!expected.sequence) continue
      const next = live([frames[i++]])
      // 正式脚本可以只更新扩展字段。旧字段仍逐帧同离线快照核对，完全相同的输入不推送。
      if (next?.status === 'ready') {
        extra = next.fields.live
        assert.equal(extra.confirmation, 'server')
        assert.equal(extra.source, 'passive')
        assert.equal(extra.valid, true)
      }
      const business = i < first
        ? { status: 'waiting', round: null, gameVersion: null, fields: {} }
        : { status: 'ready', round: expected.round, gameVersion: expected.gameVersion, fields: { ...expected.fields, live: extra } }
      const key = JSON.stringify(business)
      if (key === previous) {
        assert.equal(next, null)
      } else {
        assert.deepEqual(next, {
          ...business, mode: 'passive', matchId: 1, sequence: ++sequence, eventTime: i < first ? null : expected.eventTime,
        })
      }
      previous = key
    }
    assert.equal(i, frames.length)
  })
}

test('从本席开局到买人保留起始资金，激活档位独立于叠层，禁用棋子排除自选位', () => {
  const { frames } = sample('v3_1_1-single-early-stop')
  const live = page()
  const start = live(frames.slice(0, 6)).fields.live.value
  assert.deepEqual(Object.keys(start).sort(), ['bannedOperators', 'bossId', 'enemyTypes', 'hiddenBossId', 'strategyId'])
  assert.equal(start.bossId, 'enemy_1521_dslily')
  assert.equal(start.hiddenBossId, 'enemy_9035_acspider')
  assert.deepEqual(start.enemyTypes, ['INVISIBLE', 'DOT'])
  assert.equal(start.strategyId, 'band_sarkazb')
  assert.equal(new Set(start.bannedOperators).size, 59)
  assert.ok(start.bannedOperators.includes('幽灵鲨'))
  const { fields } = live(frames.slice(6, 34))
  const own = fields.live.value
  assert.equal(own.phase, 'prep')
  assert.equal(own.hp, 40)
  assert.deepEqual(own.funds, { money: 0, startMoney: 4, level: 1, upgradeCost: 5 })
  assert.deepEqual(own.levels.find(c => c.id === 'solo'), { id: 'solo', level: 1 })
  assert.ok(!fields.layers.value.some(c => c.id === 'solo'))
  assert.equal(fields.layers.value.find(c => c.id === 'siracusa').layers, 3)
})

test('中途接入按本席同步确认策略，缺开局不猜初始资金或敌人类型，观战不覆盖', () => {
  const { frames } = sample('v3_1-multi-no300')
  const live = page()
  const sync = frames[256]
  const seat = Buffer.from(sync.data, 'base64')[0]
  const snapshot = live(frames.slice(0, 257))
  const own = snapshot.fields.live.value
  assert.equal(snapshot.round, 12)
  assert.equal(own.phase, 'assist')
  assert.equal(own.hp, 14)
  assert.equal(own.strategyId, 'band_qalaisa')
  assert.deepEqual(own.funds, { money: 0, level: 5, upgradeCost: 12 })
  for (const key of ['bannedOperators', 'bossId', 'hiddenBossId', 'enemyTypes']) assert.ok(!(key in own))
  const watching = frames.find(f => f.dir === 's2c' && f.msg === 306 && Buffer.from(f.data, 'base64')[0] !== seat)
  assert.equal(live([{ ...watching, t: sync.t + 1 }]), null)
  // 同毫秒换回合，此次仅有阶段头，没有玩家段。
  const empty = Buffer.alloc(11)
  empty.set([seat, 3, 13])
  const next = live([{ ...sync, data: empty.toString('base64') }])
  assert.equal(next.round, 13)
  assert.equal(next.fields.layers.valid, false)
  assert.deepEqual(next.fields.live.value, { phase: 'prep', strategyId: 'band_qalaisa' })
  // 模拟多人表中缺一个完整段。保留本席段头读数，放弃无法确界的指令。
  const partial = Buffer.from(sync.data, 'base64')
  partial.writeUInt16BE(3, 11)
  const incomplete = page()([{ ...sync, data: partial.toString('base64') }]).fields.live.value
  assert.equal(incomplete.hp, 14)
  assert.equal(incomplete.strategyId, undefined)
})

test('同批只返回最后变化，清退后换局，独立页面不共享状态', () => {
  const a = page(), b = page()
  const { frames } = sample('v3_1_1-single-early-stop')
  assert.equal(a([]), null)
  const first = a([...frames.slice(0, 13), { ...frames[12], t: frames[12].t + 1 }])
  assert.equal(first.eventTime, frames[12].t)
  assert.deepEqual(first.fields.board.value, [])
  assert.equal(first.fields.shop.value.state, 'open')
  assert.equal(a([frames[12]]), null)
  const moved = a(frames.slice(13, 34))
  assert.equal(moved.fields.board.value.length, 1)
  assert.ok(moved.sequence > first.sequence)
  const waiting = a(null)
  assert.equal(waiting.status, 'waiting')
  assert.deepEqual(waiting.fields, {})
  assert.equal(waiting.matchId, 2)
  assert.equal(a(null), null)
  const next = a(sample('v3_1-multi-no300').frames.slice(0, 257))
  assert.equal(next.matchId, 2)
  assert.ok(next.sequence > waiting.sequence)
  assert.equal(next.fields.opening.valid, false)
  assert.equal(next.fields.board.value.length, 8)
  assert.equal(next.fields.shop.value.state, 'closed')
  assert.deepEqual(b(frames.slice(0, 13)), first)
})

test('不取非业务载荷，不以观战认席，版本未确认时等待，坏数据清空', () => {
  const live = page()
  const { frames } = sample('v3_1-multi-no300')
  let touched = 0
  const ignored = { get data() { touched++; throw Error() } }
  const waiting = live([
    Object.create(ignored, { dir: { value: 'c2s' }, msg: { value: 5 } }),
    Object.create(ignored, { dir: { value: 's2c' }, msg: { value: 802 } }),
    frames.find(f => f.msg === 306),
  ])
  assert.equal(touched, 0)
  assert.equal(waiting.status, 'waiting')
  assert.deepEqual(waiting.fields, {})
  live(null)
  const t = frames[256].t
  assert.equal(live([{ t, dir: 's2c', msg: 302, data: 'AQMBAAAAAAAAAAA=' }]), null)
  assert.equal(live([frames[256]]).status, 'ready')
  const error = live([{ t, dir: 's2c', msg: 302, data: '!' }])
  assert.equal(error.status, 'invalid')
  assert.deepEqual(error.fields, {})
  assert.equal(live([frames[256]]), null)
  assert.equal(live(null).status, 'waiting')
  assert.equal(live([frames[256]]).status, 'ready')
})

test('相同开局不重开，新的 300 重建，拒绝上一局迟到同步', () => {
  const live = page()
  const { frames } = sample('v3_1_1-single-early-stop')
  const first = live(frames.slice(0, 34))
  const start = frames.find(f => f.msg === 300)
  assert.equal(live([start]), null)
  const next = live([{ ...start, t: frames.at(-1).t + 1 }])
  assert.equal(next.matchId, first.matchId + 1)
  assert.equal(next.round, null)
  assert.equal(next.fields.board.valid, false)
  assert.equal(live([frames[12]]), null)
})

test('本席决策保留候选顺序，进入休整即清空', () => {
  for (const [name, start, family, count, id] of [
    ['v3_1_1-single-full', 145, 'bounty', 3, 'enemyeffect_15_5'],
    ['v3_1-multi-full', 2422, 'tactic', 6, 'allybuff_select_3'],
    ['v3_1_1-multi-full', 1982, 'shop', 6, 'chess_item_6_09_e_a'],
  ]) {
    const { frames } = sample(name)
    const live = page()
    const current = live(frames.slice(0, start))
    const pool = current.fields.live.value.decision
    assert.equal(pool.family, family)
    assert.equal(pool.ids.length, count)
    assert.equal(pool.ids[0], id)
    const end = frames.findIndex((f, i) => i >= start && f.msg === 302 && Buffer.from(f.data, 'base64')[1] === 3)
    assert.ok(end >= start)
    assert.equal(live(frames.slice(start, end + 1)).fields.live.value.decision, undefined)
  }
})
