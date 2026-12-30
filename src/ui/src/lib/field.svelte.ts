// 场上识别、地图与站位推荐。手动推演仅属于当前棋盘组件。
import { api } from './api'
import { app } from './state.svelte'
import { watchCurrent, watchSnapshot } from './matchSource'
import type { BoardView, FieldCell, FieldState, PlacementPlan } from './api'

/** 棋盘格的地形字母（BoardView.cells：X 不能放、G 地面、H 高台、T 特殊地面、D 防守点、S 出生点）；没有数据为 null */
export const terrainOf = (b: BoardView | null, col: number, row: number) => b?.cells?.[row]?.[col + 2] ?? null
/** 能放人的格子：整备区 1～10；棋盘按 cells 里 G / H / T，没有数据时列 0～6、行 0～3 */
export const placeable = (b: BoardView | null, c: FieldCell) => {
  if (c.zone === 'bench') return c.col >= 1 && c.col <= 10
  if (c.col < 0 || c.col > 6 || c.row < 0 || c.row > 3) return false
  const t = terrainOf(b, c.col, c.row)
  return t === null || 'GHT'.includes(t)
}

// 旧宿主没有 board / placement（任务 169 之前）时当作没有，不挡住界面启动
const [field0, board0, plan0] = app.sourceKind ? [null, null, null] : await Promise.all([api.field(), api.board().catch(() => null), api.placement().catch(() => null)])

class FieldStore {
  state = $state<FieldState | null>(field0)
  board = $state<BoardView | null>(board0)
  private latestPlan = $state<PlacementPlan | null>(plan0)
  plan = $derived(app.livePassive && (!app.liveReady || !this.state || this.latestPlan?.basedOn !== this.state.updatedAt)
    ? null : this.latestPlan)
  /** 正在手动识别（「识别」按钮或快捷键） */
  recognizing = $state(false)
  /** 识别后站位推荐还在后台算（任务 272 起名字先出、推荐后到；收到 placement 推送就结束） */
  planPending = $state(false)
  /** 推演期间识别快捷键与棋盘上的识别按钮一起停用。 */
  previewing = false

  units = $derived(this.state?.units ?? [])
  pending = $derived(this.units.filter((u) => u.status === 'pending'))
  /** 推荐是不是依据当前的场上状态算的 */
  planStale = $derived(!!this.plan && !!this.state && this.plan.basedOn !== this.state.updatedAt)

  constructor() {
    $effect.root(() => {
      $effect(() => {
        if (!app.sourceKind) return
        app.matchEpoch
        this.state = this.board = this.latestPlan = null
        this.recognizing = this.planPending = false
      })
      $effect(() => {
        if (!app.canRecognize && !app.liveReady) return
        app.matchEpoch
        const passive = app.liveReady
        const round = passive ? app.round : null
        const setField = (f: FieldState | null) => {
          if (passive) {
            this.state = f?.round === round ? f : null
            return
          }
          this.state = f
        }
        const setBoard = (b: BoardView | null) => {
          this.board = !passive || (round !== null && b?.round === round) ? b : null
        }
        const setPlan = (p: PlacementPlan | null) => {
          this.latestPlan = p
          this.planPending = false
        }
        const live = app.sourceKind === 'live'
        const offField = live ? watchCurrent(api.onField, api.field, setField) : watchSnapshot(api.onField, null, setField)
        const offBoard = live ? watchCurrent(api.onBoard, api.board, setBoard) : watchSnapshot(api.onBoard, null, setBoard)
        const offPlan = live ? watchCurrent(api.onPlacement, api.placement, setPlan) : watchSnapshot(api.onPlacement, null, setPlan)
        if (passive) this.state = this.board = this.latestPlan = null
        return () => { offField(); offBoard(); offPlan() }
      })
    })
    api.onFieldHotkey(() => this.recognize(true))
  }

  /** 认一次场上，结果经 onField / onPlacement 推回来；失败把原因用提示条显示。快捷键触发时成功也提示一下（人在看游戏） */
  async recognize(byKey = false) {
    if (this.previewing || this.recognizing || !app.canRecognize) return
    const epoch = app.matchEpoch
    this.recognizing = true
    this.planPending = true
    try {
      const f = await api.recognizeField()
      if (byKey) app.showToast(`场上已识别：${f.units.length} 人`, false, epoch)
    } catch (e) {
      if (epoch !== app.matchEpoch) return
      this.planPending = false
      app.showToast((e as Error).message, true, epoch)
    } finally {
      if (epoch === app.matchEpoch) this.recognizing = false
    }
  }

  async confirm(cell: FieldCell, operator: string | null) {
    const epoch = app.matchEpoch
    const state = await api.setFieldOperator(cell, operator)
    if (epoch === app.matchEpoch) this.state = state
  }
}

export const field = new FieldStore()
