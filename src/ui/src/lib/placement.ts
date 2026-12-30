import type { Api, Facing, FieldCell, FieldUnit, PlacementMove, PlacementOutcome, PlacementPreview, PlacementPreviewRequest } from './api/types'

export const cellKey = (c: FieldCell) => `${c.zone}:${c.col}:${c.row}`
export const sameCell = (a: FieldCell, b: FieldCell) => a.zone === b.zone && a.col === b.col && a.row === b.row
const cell = ({ zone, col, row }: FieldCell) => ({ zone, col, row })

// 干员身份始终用现场原格，不能用姓名，也不能在互换后用新格回查。
export function layoutOf(units: FieldUnit[], moves: PlacementMove[] = []) {
  return units.map(unit => {
    const move = moves.find(m => sameCell(m.from, unit))
    return { unit, at: cell(move?.to ?? unit), facing: move ? move.facing : unit.facing ?? null }
  })
}

export type Layout = ReturnType<typeof layoutOf>
export function movePiece(layout: Layout, from: FieldCell, to: FieldCell) {
  const origin = layout.find(p => sameCell(p.unit, from))!.at
  return layout.map(p => {
    const dest = sameCell(p.at, origin) ? to : sameCell(p.at, to) ? origin : null
    // 暂时挪到整备区再上场，仍沿用原先的方向。发请求时整备区不带朝向。
    return dest ? { ...p, at: cell(dest) } : p
  })
}

export function facePiece(layout: Layout, from: FieldCell, facing: Facing | null) {
  return layout.map(p => sameCell(p.unit, from) ? { ...p, facing } : p)
}

export function overrides(layout: Layout): PlacementPreviewRequest['moves'] {
  return layout.filter(p => !sameCell(p.unit, p.at) || p.facing !== (p.unit.facing ?? null))
    .map(({ unit, at, facing }) => ({ from: cell(unit), to: cell(at), facing: at.zone === 'board' ? facing : null }))
}

// 每次编辑只保留最新请求。组件卸载、还原或依据变化时，连已发出请求的回包也一起作废。
export function schedulePreview(run: Api['previewPlacement'], request: PlacementPreviewRequest, accept: (reply: PlacementPreview) => void) {
  let active = true
  const timer = setTimeout(async () => {
    let reply: PlacementPreview
    try {
      reply = await run(request)
    } catch {
      reply = { outcome: null, assumptions: [], error: '推演失败，请重新尝试' }
    }
    if (active) accept(reply)
  }, 180)
  return () => { active = false; clearTimeout(timer) }
}

export function layerGain(outcome: PlacementOutcome | null, id: string) {
  const n = outcome?.layers.find(x => x.covenant === id)?.layers
  if (n === undefined) return '未估算'
  const rounded = Math.round(n * 100) / 100
  if (!rounded && n) return n > 0 ? '<0.01' : '−<0.01'
  return rounded > 0 ? `+${rounded}` : String(rounded)
}
