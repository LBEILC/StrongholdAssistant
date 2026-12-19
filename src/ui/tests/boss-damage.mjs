import assert from 'node:assert/strict'
import { share, totals } from '../src/lib/damage.ts'

const row = { seats: [0, null, 300, 700], operators: [{ seat: 3, name: '测试', damage: 123 }] }
assert.deepEqual(totals(row), { sum: 1000, count: 3 })
assert.equal(share(null, 1000), '—')
assert.equal(share(0, 0), '—')
assert.equal(share(0, 1000), '0.0%')
assert.equal(share(300, 1000), '30.0%')
assert.equal(share(1, 3), '33.3%')
