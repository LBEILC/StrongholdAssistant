import type { Api, AppInfo, BoardView, MatchInfo, MatchSource } from './api/types'

export const sourceNames = { passive: '旁路监听', screenshot: '截图识别' } as const

export function sourceKind(info: AppInfo) {
  if (info.matchSourcePreview === true) return 'preview'
  if (info.matchSourceLive === true) return 'live'
  return null
}

export function sourceStatus({ status, mode }: MatchSource, preview = false) {
  return {
    waiting: mode === 'screenshot' ? '等待识别结果' : preview ? '等待回放数据' : '等待对局数据',
    ready: mode === 'screenshot' ? '已收到识别结果' : preview ? '已读取回放' : '已收到对局数据',
    disconnected: '数据来源已断开',
    denied: '缺少管理员权限',
    invalid: '数据解析失败',
    componentUnavailable: 'Windows 监听组件不可用',
    incompatible: '不支持此对局数据版本',
  }[status]
}

export function passiveIssue(status: MatchSource['status']) {
  if (status === 'denied') return '内置旁路需要管理员权限。请以管理员身份重启助手，或手动选择「截图识别」。'
  if (status === 'componentUnavailable') return 'Windows 监听组件 PktMonApi.dll 或其接口不可用。可手动选择「截图识别」。'
  if (status === 'incompatible') return '助手暂不支持当前对局的数据版本。可手动选择「截图识别」。'
}

export const emptyMatch = (): MatchInfo => ({
  source: 'none', strategyId: null, covenants: [], bannedOperators: [], bossId: null, enemyTypes: [],
  banGroups: [], solo: false, awaitingDetail: false, bansScanned: false, mode: null, economy: null,
  strategySource: null, roundEnemies: null, customPicks: null,
})

export interface SourceView {
  source: MatchSource | null
  terrain: BoardView | null
  switching: boolean
  error: 'read' | 'switch' | null
}

// 切到截图时宿主可能已发过首帧。订阅后补读一次，更新的推送和退订都让慢回读失效。
export function watchSnapshot<T>(listen: (cb: (value: T) => void) => () => void, read: (() => Promise<T>) | null, apply: (value: T) => void) {
  let pending = true
  const off = listen(value => {
    pending = false
    apply(value)
  })
  if (read) void read().then(value => { if (pending) apply(value) }, () => {})
  return () => {
    pending = false
    off()
  }
}

// 场上、路线和站位事件没有局号。正式双模式只用它们通知重读，换源、换局后废弃在途响应。
export function watchCurrent<T>(listen: (cb: () => void) => () => void, read: () => Promise<T | null>, apply: (value: T | null) => void) {
  let revision = 0
  async function refresh() {
    const request = ++revision
    const value = await read().catch(() => null)
    if (request === revision) apply(value)
  }
  const off = listen(refresh)
  void refresh()
  return () => { ++revision; off() }
}

export function currentReplay(enabled: boolean, view: SourceView, match: MatchInfo) {
  if (enabled && !view.switching && view.error !== 'read' && view.source?.mode === 'passive' && view.source.status === 'ready')
    return match.replayTable ?? undefined
}

// 旧的 match 事件不带来源和局号，只用于通知重读，
// 即使切回同一来源，迟到事件也只能读到宿主当前局的完整快照。
export function bindMatchSource(
  api: Pick<Api, 'matchSource' | 'selectMatchSource' | 'onMatchSource' | 'match' | 'onMatch' | 'board'>,
  view: SourceView,
  apply: (match: MatchInfo) => void,
  clear: () => void,
  readTerrain = true,
) {
  let revision = 0

  async function refresh() {
    if (view.switching) return
    const request = ++revision
    const [source, match] = await Promise.all([api.matchSource().catch(() => null), api.match().catch(() => null)])
    if (revision !== request) return
    view.terrain = null
    const previous = view.source
    const sameMode = source && (!previous || source.mode === previous.mode)
    if (sameMode) view.source = source
    if (!sameMode || !match) {
      clear()
      view.error = 'read'
      return
    }
    if (previous && previous.status !== source.status && source.status !== 'ready') clear()
    if (view.error === 'read') view.error = null
    // 状态和本局是两次桥接读取。失联时即使读到了旧帧，也不再展示其敌情和层数。
    if (source.mode === 'passive' && source.status !== 'ready') {
      apply(match.source === 'manual' ? {
        ...emptyMatch(), source: 'manual', covenants: match.covenants, bannedOperators: match.bannedOperators,
        strategyId: match.strategyId, strategySource: match.strategySource,
      } : emptyMatch())
      return
    }
    apply(match)
    // 地形只能取自同一次读取。棋盘坐标不依赖地形，缺图或跨回合时仍可展示站位。
    const replay = currentReplay(true, view, match)
    if (readTerrain && replay?.board && replay.round !== null) {
      const board = await api.board().catch(() => null)
      if (request === revision && board?.round === replay.round) view.terrain = board
    }
  }

  api.onMatchSource(refresh)
  api.onMatch(refresh)
  void refresh()

  async function select(mode: MatchSource['mode']) {
    if (view.switching || !view.source || view.source.mode === mode) return
    view.switching = true
    view.terrain = null
    view.error = null
    ++revision
    const source = await api.selectMatchSource(mode).catch(() => null)
    if (source?.mode === mode) {
      clear()
      view.source = source
    } else {
      view.error = 'switch'
    }
    view.switching = false
    // 选择期间可能收到多条通知。无论是否切换成功，只取最后的局面。
    await refresh()
  }

  return { select, refresh }
}
