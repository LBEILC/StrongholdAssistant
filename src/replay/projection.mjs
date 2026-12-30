const covenantId = row => row.id.replace(/Ship$/, '')
// 上游 302 同步、306 快照、354 回执中的回合位置。先排除旧回合，避免回写状态机内部缓存。
export const roundOffset = new Map([[302, 2], [306, 3], [354, 10]])

// 仅投影业务字段。赛前选项不代表最终选择，客户端全局预告也不代表本回合敌情。
export function project(state, roundStart) {
  const { modeId, mapId, banPool, round, wave } = state
  const values = {}
  if (modeId && mapId) values.opening = { modeId, mapId }
  if (banPool?.source === 'prematch' && !mapId && !round) {
    values.banOptions = banPool.options.map(o => o.bonds.map(covenantId))
  }
  if (banPool?.source === 'battle') values.bans = banPool.bonds.map(covenantId)
  if (wave && wave.round === round) {
    values.enemies = { scope: wave.scope ?? 'local', items: wave.enemies }
  }
  const layers = state.covenants.filter(c =>
    c.source === 'server' && c.stackCount !== null && c.syncedAt >= roundStart)
  if (layers.length) values.layers = layers.map(c => ({ id: covenantId(c), layers: c.stackCount }))

  // 只取本席本回合。结算覆盖上报，不把排名、里程碑或别人的伤害相加。
  const row = state.damage.find(d => d.round === round)
  const settled = row?.players.find(p => p.seat === state.mySeat && p.source === 'settlement')
  if (settled) {
    values.damage = settled.damage
    return { values, damageEvidence: 'settlement' }
  }
  const hits = row?.operators.filter(o => o.seat === state.mySeat && o.hits > 0)
  if (hits?.length) {
    values.damage = hits.reduce((sum, o) => sum + o.reported, 0)
    return { values, damageEvidence: 'reported' }
  }
  return { values }
}
