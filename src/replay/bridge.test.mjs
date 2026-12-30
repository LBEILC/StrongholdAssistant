import assert from 'node:assert/strict'
import { test } from 'node:test'
import { mkdtempSync, readFileSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { SourceBridge } from './bridge.mts'
import { openBridge } from './profile.mjs'

const all = {
  opening: { modeId: 'solo', mapId: 'm01' },
  bans: ['yan'], banOptions: [['yan'], ['egir']],
  enemies: { scope: 'local', items: [{ id: 'a', name: '源石虫', count: 1 }] },
  layers: [{ id: 'ursus', layers: 0 }], damage: 0,
  board: [], bench: { units: [], items: [] }, shop: { state: 'closed' },
}
const reading = (sequence, values = all, round = 2) => ({ sequence, round, eventTime: 10 + sequence, values })
const unknown = { valid: false, source: 'unknown', confirmation: 'unknown', value: null }

test('只记模式，切换立即清空旧输入，切回后旧回调仍失效', t => {
  const dir = mkdtempSync(join(tmpdir(), 'replay-'))
  t.after(() => rmSync(dir, { recursive: true }))
  const file = join(dir, 'mode')
  const bridge = openBridge(file)
  bridge.startMatch()
  assert.equal(bridge.mode, 'passive')
  assert.equal(bridge.connect('screenshot'), null)
  const passive = bridge.connect('passive')
  passive.publish(reading(1))
  for (const field of Object.values(bridge.snapshot().fields)) assert.equal(field.source, 'passive')
  assert.equal(bridge.snapshot().fields.damage.confirmation, 'reported')

  bridge.select('screenshot')
  assert.equal(bridge.connect('passive'), null)
  assert.equal(openBridge(file).mode, 'screenshot')
  assert.equal(bridge.snapshot().round, null)
  for (const field of Object.values(bridge.snapshot().fields)) assert.deepEqual(field, unknown)
  const screenshot = bridge.connect('screenshot')
  screenshot.publish(reading(1, { bans: [] }))
  assert.deepEqual(bridge.snapshot().fields.bans.value, [])
  assert.deepEqual(bridge.snapshot().fields.damage, unknown)
  screenshot.publish(reading(2))
  for (const field of Object.values(bridge.snapshot().fields)) {
    assert.equal(field.source, 'screenshot')
    assert.equal(field.confirmation, 'observed')
  }
  assert.equal(bridge.snapshot().fields.damage.value, 0)
  bridge.select('passive')
  assert.equal(openBridge(file).mode, 'passive')
  assert.equal(readFileSync(file, 'utf8'), 'passive')
  assert.equal(screenshot.publish(reading(3)), false)
  assert.equal(passive.publish(reading(4)), false)
  passive.fail('invalid', 15)
  assert.equal(bridge.snapshot().status, 'waiting')
  for (const field of Object.values(bridge.snapshot().fields)) assert.deepEqual(field, unknown)
})

test('缺项、断线、版本不符与解析失败均不切换或混用，手动修正按局和回合生效', () => {
  const bridge = new SourceBridge()
  bridge.startMatch()
  const passive = bridge.connect('passive')
  passive.publish(reading(1))
  bridge.correct('bans', [], 12)
  bridge.correct('damage', 8, 13)
  passive.publish(reading(2, { bans: ['egir'] }))
  assert.equal(bridge.snapshot().fields.bans.source, 'manual')
  assert.deepEqual(bridge.snapshot().fields.bans.value, [])
  assert.deepEqual(bridge.snapshot().fields.layers, unknown)
  for (const reason of ['disconnected', 'incompatible', 'invalid']) {
    const writer = bridge.connect('passive')
    writer.publish(reading(3))
    writer.fail(reason, 19)
    const s = bridge.snapshot()
    assert.equal(s.mode, 'passive')
    assert.equal(s.status, reason)
    assert.deepEqual(s.fields.enemies, unknown)
    assert.equal(s.fields.damage.value, 8)
    assert.equal(writer.publish(reading(4)), false)
  }
  bridge.select('screenshot')
  const shot = bridge.connect('screenshot')
  shot.publish(reading(1))
  assert.equal(bridge.snapshot().fields.damage.source, 'manual')
  shot.publish(reading(2, {}, 3))
  assert.deepEqual(bridge.snapshot().fields.damage, unknown)
  assert.equal(bridge.snapshot().fields.bans.source, 'manual')
  assert.equal(shot.publish(reading(3, all, 2)), false)
  assert.equal(shot.publish(reading(2, all, 3)), false)
  shot.publish(reading(4, all, 3))
  bridge.correct('bans', null, 20)
  assert.equal(bridge.snapshot().fields.bans.source, 'screenshot')
  bridge.correct('bans', [], 21)
  bridge.startMatch()
  assert.equal(bridge.snapshot().matchId, 2)
  assert.equal(shot.publish(reading(5)), false)
  for (const field of Object.values(bridge.snapshot().fields)) assert.deepEqual(field, unknown)
})
