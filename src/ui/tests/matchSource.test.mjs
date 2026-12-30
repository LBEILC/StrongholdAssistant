import test from 'node:test'
import assert from 'node:assert/strict'
import { setImmediate } from 'node:timers/promises'
import { bindMatchSource, currentReplay, emptyMatch, passiveIssue, sourceStatus, sourceKind, watchCurrent, watchSnapshot } from '../src/lib/matchSource.ts'
import { liveAdvice, replaySlots, shopMark } from '../src/lib/replay.ts'

test('只接受宿主明确给出的能力，正式来源不使用预览文案', () => {
  for (const info of [{}, { matchSourceLive: false, matchSourcePreview: false }, { matchSourceLive: 'true' }])
    assert.equal(sourceKind(info), null)
  assert.equal(sourceKind({ matchSourceLive: true }), 'live')
  assert.equal(sourceKind({ matchSourcePreview: true }), 'preview')
  for (const mode of ['passive', 'screenshot']) {
    for (const status of ['waiting', 'ready', 'invalid', 'incompatible', 'disconnected', 'denied'])
      assert.doesNotMatch(sourceStatus({ mode, status }), /离线|回放|预览/)
  }
  assert.equal(sourceStatus({ mode: 'passive', status: 'waiting' }, true), '等待回放数据')
  assert.equal(sourceStatus({ mode: 'passive', status: 'ready' }, true), '已读取回放')
})

test('截图首帧可回读，场上推送优先，切走后丢弃未完成的回读', async () => {
  const seen = []
  const listeners = new Set()
  const listen = cb => {
    listeners.add(cb)
    return () => listeners.delete(cb)
  }
  const subscribe = read => watchSnapshot(listen, read, value => seen.push(value))
  let stop = subscribe(async () => '首帧')
  await setImmediate()
  stop()
  const late = Promise.withResolvers()
  stop = subscribe(() => late.promise)
  listeners.forEach(cb => cb('推送'))
  late.resolve('旧回读')
  await setImmediate()
  stop()
  const switched = Promise.withResolvers()
  stop = subscribe(() => switched.promise)
  stop()
  switched.resolve('已切走')
  await setImmediate()
  assert.equal(listeners.size, 0)
  assert.deepEqual(seen, ['首帧', '推送'])
})

// 宿主命令读当前快照，事件可以迟到，且不保证排在命令回应之后。
async function setup(mode = 'passive') {
  const host = {
    source: { mode, status: 'waiting' },
    match: emptyMatch(),
    selections: [],
    async matchSource() { return host.source },
    async selectMatchSource(next) {
      host.selections.push(next)
      host.match = emptyMatch()
      host.source = { mode: next, status: 'waiting' }
      host.pushSource(host.source)
      host.pushMatch(host.match)
      return host.source
    },
    onMatchSource(cb) { host.pushSource = cb },
    onMatch(cb) { host.pushMatch = cb },
  }
  const view = { source: null, error: null, switching: false, terrain: null }
  const api = {
    ...host,
    match: async () => host.match,
    board: async () => null,
  }
  const preview = bindMatchSource(api, view, (m) => { view.match = m }, () => { view.match = emptyMatch() })
  await setImmediate()
  return { host, api, view, preview }
}

test('两种已保存的选择都从宿主读取，不主动写入；同一选择不重复提交', async () => {
  for (const mode of ['passive', 'screenshot']) {
    const { host, view, preview } = await setup(mode)
    assert.equal(view.source.mode, mode)
    await preview.select(mode)
    assert.deepEqual(host.selections, [])
  }
})

test('缺少管理员权限仍保留旁路，用户可手动切到截图并切回受限的旁路', async () => {
  const { api, host, view, preview } = await setup()
  const denied = { mode: 'passive', status: 'denied' }
  host.source = denied
  await host.pushSource(denied)
  assert.equal(sourceStatus(view.source), '缺少管理员权限')
  assert.deepEqual(host.selections, [])
  await preview.select('screenshot')
  assert.deepEqual(view.source, { mode: 'screenshot', status: 'waiting' })
  api.selectMatchSource = async mode => {
    host.selections.push(mode)
    host.source = denied
    return denied
  }
  await preview.select('passive')
  assert.deepEqual(view.source, denied)
  assert.equal(view.error, null)
  assert.deepEqual(host.selections, ['screenshot', 'passive'])
})

test('区分系统监听组件与对局版本，只有手动选择才使用截图', async () => {
  for (const [status, label, hint] of [
    ['componentUnavailable', 'Windows 监听组件不可用', /PktMonApi\.dll 或其接口不可用/],
    ['incompatible', '不支持此对局数据版本', /对局的数据版本/],
  ]) {
    const { host, view, preview } = await setup()
    host.source = { mode: 'passive', status }
    await host.pushSource(host.source)
    assert.equal(sourceStatus(view.source), label)
    assert.match(passiveIssue(view.source.status), hint)
    assert.match(passiveIssue(view.source.status), /手动选择「截图识别」/)
    assert.deepEqual(host.selections, [])
    await preview.select('screenshot')
    assert.deepEqual(host.selections, ['screenshot'])
    assert.deepEqual(view.source, { mode: 'screenshot', status: 'waiting' })
    assert.equal(passiveIssue(view.source.status), undefined)
  }
})

test('两种来源缺报、断开、解析失败、版本不符都不触发切换，不补上旧字段', async () => {
  for (const mode of ['passive', 'screenshot']) {
    const { host, view } = await setup(mode)
    for (const status of ['ready', 'waiting', 'disconnected', 'invalid', 'incompatible']) {
      host.source = { mode, status }
      host.match = status === 'ready' ? { ...emptyMatch(), bannedOperators: ['甲'] } : emptyMatch()
      await host.pushSource(host.source)
      assert.deepEqual(view.source, host.source)
      assert.deepEqual(view.match, host.match)
      assert.ok(sourceStatus(view.source))
    }
    assert.deepEqual(host.selections, [])
  }
})

test('请求进行中不抢先切换，重复点击合并；拒绝或未切换都保留之前的选择', async () => {
  const { api, view, preview } = await setup()
  const pending = Promise.withResolvers()
  let calls = 0
  api.selectMatchSource = () => { calls++; return pending.promise }
  const first = preview.select('screenshot')
  await preview.select('screenshot')
  assert.equal(calls, 1)
  assert.ok(view.switching)
  assert.equal(view.source.mode, 'passive')
  pending.reject(new Error('无权限'))
  await first
  assert.equal(view.error, 'switch')
  assert.equal(view.source.mode, 'passive')
  assert.equal(view.switching, false)
  api.selectMatchSource = api.matchSource
  await preview.select('screenshot')
  assert.equal(view.error, 'switch')
  assert.equal(view.source.mode, 'passive')
})

test('切换前的慢请求、切回后的旧事件都不能复原旧局面', async () => {
  const { api, host, view, preview } = await setup()
  const previous = { ...emptyMatch(), source: 'manual', bannedOperators: ['甲'] }
  const late = Promise.withResolvers()
  host.match = previous
  await host.pushMatch(previous)
  const read = api.match
  api.match = () => late.promise
  const stale = host.pushMatch(previous)
  api.match = read
  await preview.select('screenshot')
  assert.deepEqual(view.match, emptyMatch())
  await preview.select('passive')
  late.resolve(previous)
  await stale
  await host.pushSource({ mode: 'screenshot', status: 'ready' })
  await host.pushMatch(previous)
  assert.deepEqual(view.match, emptyMatch())
  assert.deepEqual(view.source, { mode: 'passive', status: 'waiting' })
  assert.deepEqual(host.selections, ['screenshot', 'passive'])
})

test('换局时后到的旧读取不覆盖新局，切换后重读失败仍保留新选择', async () => {
  const { api, host, view, preview } = await setup()
  const late = Promise.withResolvers()
  const read = api.match
  api.match = () => late.promise
  const stale = host.pushSource(host.source)
  api.match = read
  host.match = { ...emptyMatch(), source: 'manual', bannedOperators: ['乙'] }
  await host.pushMatch(host.match)
  late.resolve(emptyMatch())
  await stale
  assert.deepEqual(view.match, host.match)
  api.match = async () => { throw new Error('读取失败') }
  await preview.select('screenshot')
  assert.equal(view.source.mode, 'screenshot')
  assert.equal(view.error, 'read')
  assert.deepEqual(view.match, emptyMatch())
  api.match = read
  await host.pushMatch(host.match)
  assert.equal(view.error, null)
})

test('切换回执没有伴随推送也重读，保留宿主确认的手动修正，之后继续接收通知', async () => {
  const { api, host, view, preview } = await setup('screenshot')
  const previous = { ...emptyMatch(), bannedOperators: ['甲'], bossId: 'old' }
  host.match = previous
  await host.pushMatch(previous)
  api.selectMatchSource = async (mode) => {
    host.source = { mode, status: 'ready' }
    host.match = { ...emptyMatch(), source: 'manual', bannedOperators: ['乙'] }
    return host.source
  }
  await preview.select('passive')
  assert.deepEqual(view.match, host.match)
  host.match = { ...host.match, covenantBar: [{ id: 'mira', layers: 0, level: null, round: 6, at: '' }] }
  await host.pushMatch(host.match)
  assert.deepEqual(view.match, host.match)
  host.source = { mode: 'passive', status: 'disconnected' }
  host.match = { ...emptyMatch(), source: 'manual', bannedOperators: ['乙'] }
  await host.pushSource(host.source)
  assert.deepEqual(view.match, host.match)
  assert.deepEqual(view.source, host.source)
})

const replay = {
  matchId: 1, sequence: 1, round: 14, board: [], bench: { units: [], items: [] },
  shop: { state: 'open', money: 0, level: 5, upgradeCost: 8, offers: [] },
}

test('实时旁路逐回合替换本席，异常与旧快照相遇时清除临时数据，随后可在原模式接收新局', async () => {
  const { host, view, api } = await setup()
  host.source = { mode: 'passive', status: 'ready' }
  api.board = async () => ({ mapId: 'm05', round: host.match.replayTable.round })
  for (const status of ['waiting', 'invalid', 'incompatible', 'componentUnavailable', 'disconnected', 'denied']) {
    host.match = {
      ...emptyMatch(), source: 'manual', bannedOperators: ['甲'], replayTable: replay,
      roundEnemies: { round: 14, enemies: [{ name: '乙' }] }, covenantBar: [{ id: 'mira', layers: 0 }],
    }
    await host.pushMatch(host.match)
    assert.equal(view.terrain.round, 14)
    assert.equal(view.match.roundEnemies.round, 14)
    host.source = { mode: 'passive', status }
    await host.pushSource(host.source)
    assert.equal(view.terrain, null)
    assert.deepEqual(view.match, { ...emptyMatch(), source: 'manual', bannedOperators: ['甲'] })
    host.source = { mode: 'passive', status: 'ready' }
    host.match = { ...emptyMatch(), replayTable: { ...replay, matchId: 2, round: 1, shop: null } }
    await host.pushSource(host.source)
    assert.equal(view.terrain.round, 1)
    assert.deepEqual(view.match, host.match)
    host.match = { ...emptyMatch(), replayTable: { ...replay, matchId: 2, sequence: 2, round: 2, board: null } }
    await host.pushMatch(host.match)
    assert.deepEqual(view.match, host.match)
    assert.equal(view.terrain, null)
  }
  assert.deepEqual(host.selections, [])
})

test('仅启用来源协议的就绪旁路可见本席，旧宿主不读取地形', async () => {
  const { host, api, view, preview } = await setup()
  let reads = 0
  api.board = async () => { reads++; return { mapId: 'm05', round: 14 } }
  host.source.status = 'ready'
  await preview.refresh()
  assert.equal(currentReplay(true, view, view.match), undefined)
  assert.equal(reads, 0)
  host.match = { ...emptyMatch(), replayTable: replay }
  await preview.refresh()
  assert.equal(currentReplay(false, view, view.match), undefined)
  assert.equal(currentReplay(true, view, view.match), replay)
  assert.equal(view.terrain.mapId, 'm05')
  for (const status of ['disconnected', 'invalid', 'incompatible', 'waiting']) {
    host.source = { mode: 'passive', status }
    await preview.refresh()
    assert.equal(currentReplay(true, view, view.match), undefined)
    assert.equal(view.terrain, null)
  }
  await preview.select('screenshot')
  host.source.status = 'ready'
  host.match = { ...emptyMatch(), replayTable: replay }
  await preview.refresh()
  assert.equal(currentReplay(true, view, view.match), undefined)
  assert.equal(reads, 1)
})

test('迟到的地形不跨局、跨回合或跨来源，读图失败仍显示本局已知位置', async () => {
  const { host, api, view, preview } = await setup()
  const city = { mapId: 'm05', round: 14, bossRound: true }
  for (const switchMode of [false, true]) {
    host.source = { mode: 'passive', status: 'ready' }
    host.match = { ...emptyMatch(), replayTable: replay }
    const late = Promise.withResolvers()
    api.board = () => late.promise
    const first = preview.refresh()
    await setImmediate()
    assert.equal(currentReplay(true, view, view.match), replay)
    if (switchMode) {
      const changing = preview.select('screenshot')
      assert.equal(currentReplay(true, view, view.match), undefined)
      await changing
      await preview.select('passive')
    }
    const next = { ...replay, matchId: 2, bench: null, shop: null }
    host.source = { mode: 'passive', status: 'ready' }
    host.match = { ...emptyMatch(), replayTable: next }
    api.board = async () => null
    await preview.refresh()
    late.resolve(city)
    await first
    assert.equal(view.terrain, null)
    assert.equal(currentReplay(true, view, view.match), next)
    api.board = async () => ({ ...city, round: 13 })
    await preview.refresh()
    assert.equal(view.terrain, null)
    api.board = async () => { throw Error('地图读取失败') }
    await preview.refresh()
    assert.equal(view.terrain, null)
    assert.equal(currentReplay(true, view, view.match), next)
  }
})

test('读取失败清除之前的空板与货架，后到的旧响应不能复原', async () => {
  for (const method of ['matchSource', 'match']) {
    const { host, api, view, preview } = await setup()
    host.source.status = 'ready'
    host.match = { ...emptyMatch(), replayTable: replay }
    api.board = async () => ({ round: 14, mapId: 'm05' })
    await preview.refresh()
    const late = Promise.withResolvers()
    api.match = () => late.promise
    const previous = preview.refresh()
    api.match = async () => host.match
    api[method] = async () => { throw Error('读取失败') }
    await preview.refresh()
    late.resolve(host.match)
    await previous
    assert.equal(view.error, 'read')
    assert.equal(view.source.mode, 'passive')
    assert.equal(view.terrain, null)
    assert.deepEqual(view.match, emptyMatch())
  }
})

test('货架保留原始格号、冻结、零价与尾部空槽，免费三选一单独计数', () => {
  const offer = { slot: 2, price: 0, locked: true, kind: 'char', charId: null, tier: 3, elite: true, chessId: 'chess_char_3_02_b' }
  const shop = { ...replay.shop, offers: [offer] }
  assert.deepEqual(replaySlots(shop), [undefined, undefined, offer, undefined, undefined, undefined])
  for (const [level, count] of [[1, 4], [2, 5], [3, 5], [4, 6], [5, 6], [6, 6]])
    assert.deepEqual(replaySlots({ ...shop, offers: [], level }), Array(count).fill(undefined))
  const choice = [0, 1, 2].map(slot => ({ ...offer, slot }))
  assert.deepEqual(replaySlots({ ...shop, state: 'choice', offers: choice }), choice)
})

test('双模式场上、路线和推荐重读当前结果，换局或切走后不接收旧事件内容与在途回读', async () => {
  const seen = []
  let notify
  const listen = cb => {
    notify = cb
    return () => { notify = null }
  }
  const late = Promise.withResolvers()
  let snapshot = late.promise
  const subscribe = () => watchCurrent(listen, async () => snapshot, s => seen.push(s))
  let stop = subscribe()
  snapshot = '本回合'
  await notify('上回合')
  late.resolve('旧首帧')
  await setImmediate()
  const switched = Promise.withResolvers()
  snapshot = switched.promise
  const first = notify('上局')
  stop()
  assert.equal(notify, null)
  snapshot = '新局'
  stop = subscribe()
  await setImmediate()
  switched.resolve('切换前请求')
  await first
  snapshot = null
  await notify('前一来源')
  stop()
  assert.deepEqual(seen, ['本回合', '新局', null])
})

test('货架按宿主槽号区分关键、普通追踪和可抓，未追踪、空槽和旧宿主不虚构结果', () => {
  const marks = [
    { slot: 5, tracked: true, secondary: false, key: false },
    { slot: 3, tracked: false, secondary: false, key: false },
    { slot: 0, tracked: false, secondary: true, key: false },
    { slot: 2, tracked: true, secondary: false, key: true },
  ]
  assert.deepEqual([0, 1, 2, 3, 4, 5].map(slot => shopMark(marks, slot)), ['pickable', null, 'key', null, null, 'tracked'])
  assert.equal(shopMark(undefined, 0), null)
})

test('商店建议只绑定同局同帧的普通货架，买人需匹配原始槽号和实际干员编号', () => {
  const card = { slot: 2, kind: 'char', charId: 'char_437_mizuki', chessId: 'chess_char_4_11_a' }
  const table = { ...replay, shop: { ...replay.shop, offers: [card] } }
  const a = { liveMatchId: 1, liveSequence: 1, status: 'ready', action: { kind: 'buy', shopSlot: 2, targetId: card.charId } }
  assert.equal(liveAdvice(table, a), a)
  for (const other of [undefined, { ...table, matchId: 2 }, { ...table, sequence: 2 },
    { ...table, shop: null }, { ...table, shop: { state: 'closed' } }, { ...table, shop: { ...table.shop, state: 'choice' } }])
    assert.equal(liveAdvice(other, a), null)
  for (const offer of [null, { ...card, slot: 1 }, { ...card, kind: 'item' }, { ...card, charId: null }, { ...card, charId: 'other' }])
    assert.equal(liveAdvice({ ...table, shop: { ...table.shop, offers: offer ? [offer] : [] } }, a), null)
  assert.equal(liveAdvice(table, { action: a.action }), null)
  for (const kind of ['upgrade', 'refresh']) {
    const advice = { ...a, action: { kind } }
    assert.equal(liveAdvice(table, advice), advice)
  }
  const clear = { ...a, status: 'unavailable', action: null }
  assert.equal(liveAdvice(table, clear), clear)
})

test('消息桥使用专用命令、单参数和同名事件，未订阅时不处理推送', async () => {
  const sent = []
  let receive
  globalThis.window = { chrome: { webview: {
    postMessage(message) { sent.push(message) },
    addEventListener(type, fn) { assert.equal(type, 'message'); receive = fn },
  } } }
  try {
    const { bridgeApi } = await import('../src/lib/api/bridge.ts')
    assert.equal(sent.length, 0)
    const passive = { mode: 'passive', status: 'waiting' }
    const screenshot = { mode: 'screenshot', status: 'ready' }
    const events = []
    const off = bridgeApi.onMatchSource((source) => events.push(source))
    const read = bridgeApi.matchSource()
    const select = bridgeApi.selectMatchSource('screenshot')
    assert.deepEqual(sent, [
      { id: 1, method: 'matchSource', params: [] },
      { id: 2, method: 'selectMatchSource', params: ['screenshot'] },
    ])
    receive({ data: { id: 2, result: screenshot } })
    receive({ data: { event: 'matchSource', data: screenshot } })
    off()
    receive({ data: { event: 'matchSource', data: passive } })
    receive({ data: { id: 1, result: passive } })
    assert.deepEqual(await select, screenshot)
    assert.deepEqual(await read, passive)
    assert.deepEqual(events, [screenshot])
  } finally {
    delete globalThis.window
  }
})
