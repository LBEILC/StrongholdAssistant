import { app } from './state.svelte'
import { diyPool } from './roster.svelte'
import { conditionHits } from './conditions'
import { availability, rankLineups } from './availability'

const plan = $derived.by(() => {
  const custom = diyPool()
  return availability(app.catalog, app.match, custom?.from === 'match' ? custom.names : new Set<string>())
})

const ranked = $derived(rankLineups(plan, app.lineups, app.settings.pinnedLineups, conditionHits))
const reasons = $derived(new Map(ranked.map(({ l, reason }) => [l.id, reason])))
export const matchLineups = {
  get plan() {
    return plan
  },
  get ranked() {
    return ranked
  },
  get reasons() {
    return reasons
  },
}
