import test from 'node:test'
import assert from 'node:assert/strict'
import { setImmediate } from 'node:timers/promises'
import { layoutOf, movePiece, facePiece, overrides, schedulePreview, layerGain } from '../src/lib/placement.ts'

const board = (col, row) => ({ zone: 'board', col, row })
const a = board(4, 0), b = board(4, 1), bench = { zone: 'bench', col: 2, row: 0 }
const units = [
  { ...a, operator: '水月', facing: 'right', elite: true },
  { ...b, operator: '烈夏', facing: 'left' },
  { ...bench, operator: '水月' },
]
const request = { basedOn: '现场', computedAt: '推荐', moves: [] }

test('消息桥只发一个对象，响应不推送推荐或触发游戏操作', async () => {
  let receive
  const sent = []
  globalThis.window = { chrome: { webview: {
    postMessage(message) { sent.push(message) },
    addEventListener(_, fn) { receive = fn },
  } } }
  try {
    const { bridgeApi } = await import('../src/lib/api/bridge.ts')
    const off = bridgeApi.onPlacement(() => assert.fail('不应更新推荐'))
    const arg = { ...request, moves: [{ from: a, to: a, facing: null }] }
    const result = bridgeApi.previewPlacement(arg)
    assert.deepEqual(sent, [{ id: 1, method: 'previewPlacement', params: [arg] }])
    const reply = { outcome: null, assumptions: [], error: '场上已变化' }
    receive({ data: { id: 1, result: reply } })
    assert.deepEqual(await result, reply)
    off()
  } finally {
    delete globalThis.window
  }
})

test('保持现场朝向不发覆盖，显式自动传 null，改回现场恢复稀疏', () => {
  const initial = layoutOf(units)
  assert.deepEqual(overrides(initial), [])
  const auto = facePiece(initial, a, null)
  assert.deepEqual(overrides(auto), [{ from: a, to: a, facing: null }])
  assert.deepEqual(overrides(facePiece(auto, a, 'right')), [])
  assert.deepEqual(overrides(facePiece(auto, bench, null)), overrides(auto))
  assert.equal(initial[0].facing, 'right')
})

test('连续移动、互换、转向与同名上下场按原格区分，整备区不带方向', () => {
  const empty = board(0, 1)
  const moved = movePiece(layoutOf(units), a, empty)
  assert.deepEqual(overrides(moved), [{ from: a, to: empty, facing: 'right' }])
  const swapped = movePiece(moved, a, b)
  assert.deepEqual(overrides(swapped), [{ from: a, to: b, facing: 'right' }, { from: b, to: empty, facing: 'left' }])
  const next = facePiece(movePiece(swapped, bench, b), bench, 'up')
  assert.deepEqual(overrides(next), [
    { from: a, to: bench, facing: null },
    { from: b, to: empty, facing: 'left' },
    { from: bench, to: b, facing: 'up' },
  ])
  assert.equal(next[0].unit.elite, true)
  assert.equal(movePiece(next, a, a)[0].facing, 'right')
  assert.equal(units[0].col, 4)
})

test('从推荐开始保留原位转向，自动不等于实报方向，后续手改不污染推荐', () => {
  const plan = [{ from: a, to: a, facing: 'up' }, { from: b, to: b, facing: null }]
  const draft = layoutOf(units, plan)
  assert.deepEqual(overrides(draft), plan)
  assert.deepEqual(overrides(facePiece(draft, a, 'right')), [plan[1]])
  assert.equal(plan[0].facing, 'up')
})

test('缺少结果或某个盟约时未估算，保留实报零值、小数和极小增量', () => {
  const result = { layers: [{ covenant: 'a', layers: 0 }, { covenant: 'b', layers: 1.125 }, { covenant: 'c', layers: 0.001 }] }
  assert.equal(layerGain(null, 'a'), '未估算')
  assert.equal(layerGain(result, 'x'), '未估算')
  assert.equal(layerGain(result, 'a'), '0')
  assert.equal(layerGain(result, 'b'), '+1.13')
  assert.equal(layerGain(result, 'c'), '<0.01')
})

test('快速修改只发最后一份，乱序、还原后晚到与异常都不会复活旧结果', async t => {
  t.mock.timers.enable({ apis: ['setTimeout'] })
  const pending = [], replies = []
  const run = arg => new Promise((resolve, reject) => pending.push({ arg, resolve, reject }))
  const send = () => schedulePreview(run, request, response => replies.push(response))
  const first = send()
  t.mock.timers.tick(120)
  first()
  const old = send()
  t.mock.timers.tick(180)
  assert.equal(pending.length, 1)
  assert.deepEqual(pending[0].arg, request)
  old()
  send()
  t.mock.timers.tick(180)
  pending[1].resolve({ error: '无法摆放' })
  pending[0].resolve({ outcome: { leaked: 3 } })
  await setImmediate()
  assert.deepEqual(replies, [{ error: '无法摆放' }])
  const cancel = send()
  t.mock.timers.tick(180)
  cancel()
  pending[2].reject(new Error('已切源'))
  await setImmediate()
  assert.equal(replies.length, 1)
  send()
  t.mock.timers.tick(180)
  pending[3].reject(new Error('宿主详细错误'))
  await setImmediate()
  assert.deepEqual(replies[1], { outcome: null, assumptions: [], error: '推演失败，请重新尝试' })
})
