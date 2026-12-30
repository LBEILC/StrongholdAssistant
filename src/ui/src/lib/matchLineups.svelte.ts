import { app } from './state.svelte'
import { tick } from 'svelte'
import { ELITE_COVENANT } from './opconfig'
import { conditionHits } from './conditions'
import { availability, rankLineups } from './availability'

const plan = $derived(availability(app.catalog, app.match, ELITE_COVENANT))

const ranked = $derived(rankLineups(plan, app.lineups, app.settings.pinnedLineups, conditionHits))
const reasons = $derived(new Map(ranked.map(({ l, reason }) => [l.id, reason])))

export async function showTarget() {
  app.lineupView = 'target'
  if (app.tab !== 'lineup') app.setTab('lineup')
  await tick()
  const target = document.getElementById('current-target')
  target?.closest(app.workbench ? '.page' : 'main')?.scrollTo(0, 0)
  target?.focus({ preventScroll: true })
}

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
