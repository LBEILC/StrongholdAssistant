<script lang="ts">
  import { slide } from 'svelte/transition'
  import { app } from '../lib/state.svelte'
  import { asset } from '../lib/assets'
  import { history, modeText, defaultsFromHistory } from '../lib/history.svelte'
  import { recordTime, durationMs, durationText, resultText, results, stats, pct, layerTrend, type ModeId, type RangeId } from '../lib/historyStats'
  import { charMap, itemMap, recordToLineup } from '../lib/skland'
  import type { MatchRecord, SklandRecord } from '../lib/api/types'
  import SectionHeader from '../components/SectionHeader.svelte'
  import Seg from '../components/Seg.svelte'
  import BondIcon from '../components/BondIcon.svelte'
  import Icon from '../components/Icon.svelte'
  import { openMenu } from '../lib/menu.svelte'
  import { api } from '../lib/api'

  // 历史记录：上面统计（只算有结果的局），下面一局一行，点开看详情
  $effect(() => {
    history.load().catch((e) => app.showToast(e.message, true))
  })

  let mode = $state<ModeId>('all')
  let range = $state<RangeId>('all')
  const records = $derived(history.records ?? [])
  const layerable = new Set(app.catalog.covenants.filter((c) => c.hasLayers).map((c) => c.id))
  const filtered = $derived(results(records, mode, range))
  const s = $derived(stats(filtered, layerable))
  const duration = $derived.by(() => {
    const ms = s.durationMs
    if (ms === null) return { value: '—', unit: '' }
    if (ms < 60000) return { value: Math.floor(ms / 1000), unit: '秒' }
    if (ms < 3600000) return { value: Math.floor(ms / 60000), unit: '分钟' }
    return { value: (ms / 3600000).toFixed(1), unit: '小时' }
  })
  const coverage = $derived(s.coverage.join(' · '))
  const byCov = new Map(app.catalog.covenants.map((c) => [c.id, c]))
  const byChar = charMap(app.catalog)
  const byItem = itemMap(app.catalog)

  // 近 10 场叠层图：筛选只作用于这块图，不动上面的偏好统计
  let layerCov = $state<string>('all')
  const layer = $derived(layerTrend(filtered, layerable, layerCov))
  const layerLabel = $derived(layerCov === 'all' ? '全部盟约' : (byCov.get(layerCov)?.name ?? layerCov))
  const chart = $derived.by(() => {
    const pts = layer.points
    const max = Math.max(1, ...pts.map((p) => p.layer ?? 0))
    const points = pts.map((p, i) => ({
      ...p,
      x: pts.length > 1 ? (i / (pts.length - 1)) * 100 : 50,
      y: 100 - ((p.layer ?? 0) / max) * 100,
    }))
    // 缺层数的局断开折线，不连到 0 层。
    const lines: (typeof points)[] = []
    for (const [i, p] of points.entries()) {
      if (p.layer === null) continue
      if (points[i - 1]?.layer == null) lines.push([])
      lines.at(-1)!.push(p)
    }
    return {
      points,
      lines: lines.filter((line) => line.length > 1).map((line) => ({
        first: line[0].x, last: line.at(-1)!.x, path: line.map((p) => `${p.x},${p.y}`).join(' '),
      })),
      avgY: 100 - ((layer.average ?? 0) / max) * 100,
    }
  })
  const avgLabel = $derived(layer.average === null ? '暂无记录' : `均 ${Math.round(layer.average)} 层`)
  let layerDialog = $state<HTMLDialogElement>()
  let layerPick = $state('all')
  $effect(() => {
    if (layerCov !== 'all' && !layer.options.includes(layerCov)) layerCov = 'all'
  })
  function openLayerFilter() {
    layerPick = layer.options.includes(layerCov) ? layerCov : 'all'
    if (!layerDialog) return
    layerDialog.returnValue = ''
    layerDialog.showModal()
    layerDialog.querySelector<HTMLButtonElement>('.apply')?.focus()
  }
  function onLayerFilterClose() {
    if (layerDialog?.returnValue === 'apply') {
      const valid = layerPick === 'all' || layer.options.includes(layerPick)
      layerCov = valid ? layerPick : 'all'
    }
    if (layerDialog) layerDialog.returnValue = ''
  }
  function layerTip(p: { time: string | null; layer: number | null; result: string; topId: string | null }) {
    const top = p.topId ? (byCov.get(p.topId)?.name ?? p.topId) : ''
    return `${when(p.time)} · ${p.result}\n${top ? `${top} ${p.layer} 层` : '没有叠层记录'}`
  }
  const strategyName = (id: string | null) => app.catalog.strategies.find((x) => x.id === id)?.name ?? (id ? '未知策略' : '无策略')
  const bossName = (id: string) => app.catalog.bosses.find((b) => b.id === id)?.name ?? '未知首领'

  let open = $state<string | null>(null)
  let confirmDel = $state<string | null>(null)

  const when = (iso: string | null) => {
    if (!iso) return '—'
    const d = new Date(iso)
    const p = (n: number) => String(n).padStart(2, '0')
    return `${d.getMonth() + 1}月${d.getDate()}日 ${p(d.getHours())}:${p(d.getMinutes())}`
  }
  // 逐件扣除已经归属到干员的装备。旧版战绩或部分补齐的记录仍保留其余装备。
  function unassigned(sk: SklandRecord) {
    const items = [...sk.equipment]
    for (const o of sk.operators)
      for (const id of o.equipment ?? []) {
        if (!id) continue
        const i = items.indexOf(id)
        if (i >= 0) items.splice(i, 1)
      }
    return items
  }
  function bossText(b: SklandRecord['bosses'][number]) {
    const result = b.killed == null ? '结果未知' : b.killed ? '已击败' : '未击败'
    return `${b.hidden ? '隐秘·' : ''}${bossName(b.id)}（${result}）`
  }

  // 从战绩生成「我的默认」技能、模组：编辑阵容时加干员就默认用自己常用的那套
  function makeDefaults() {
    const d = defaultsFromHistory(records, byChar)
    const n = Object.keys(d).length
    if (!n) return app.showToast('战绩里没有技能记录，先「从森空岛更新」', true)
    app.settings.operatorDefaults = { ...app.settings.operatorDefaults, ...d }
    app.saveSettings()
    app.showToast(`已按战绩设好 ${n} 名干员的默认技能和模组`)
  }
  async function sync() {
    try {
      const got = await history.sync()
      if (got) app.showToast(`已从森空岛读到 ${got.length} 局`)
    } catch (e) {
      app.showToast((e as Error).message, true)
    }
  }
  function toLineup(r: MatchRecord) {
    if (r.skland) return app.importLineup(recordToLineup(r.skland, app.catalog).lineup, false)
    const l = r.local!.lineup!
    app.importLineup({ ...$state.snapshot(l), id: '', name: `${when(r.time)} ${l.name}`.slice(0, 30), source: 'user' }, false)
  }
  async function del(id: string) {
    if (confirmDel !== id) return void (confirmDel = id)
    await history.remove(id)
    confirmDel = null
    open = null
  }

  // 右键一局：展开、生成阵容、复制摘要、删除
  function recordMenu(ev: MouseEvent, r: MatchRecord) {
    const sk = r.skland
    const lo = r.local
    const canMake = !!sk || !!lo?.lineup
    const summary = [when(r.time), modeText(r), strategyName(sk?.strategyId ?? lo?.strategyId ?? null), sk ? (sk.success ? '通关' : resultText(sk)) : lo?.lastRound ? `到第 ${lo.lastRound} 回合` : ''].filter(Boolean).join(' · ')
    openMenu(ev, {
      title: when(r.time),
      sub: modeText(r),
      items: [
        { label: open === r.id ? '收起' : '展开', icon: open === r.id ? 'arrowUp' : 'arrowDown', run: () => ((open = open === r.id ? null : r.id), (confirmDel = null)) },
        { label: '生成阵容', icon: 'add', disabled: !canMake, run: () => toLineup(r) },
        { label: '复制这局的摘要', icon: 'copy', run: () => api.copyText(summary).then(() => app.showToast('已复制')) },
        'sep',
        { label: '删除这条记录', icon: 'trash', tone: 'danger', confirm: '再点一次删除', run: () => history.remove(r.id) },
      ],
    })
  }

  // 分组可折叠，状态记在本机（同本局页）
  const shown = (key: string) => !app.folded[`history.${key}`]
  const fold = (key: string) => () => app.toggleFold(`history.${key}`)
  const sl = { duration: 180 }

  // 资金曲线：每回合起始资金，折线 + 点
  function curve(rounds: { round: number; startMoney: number }[]) {
    const max = Math.max(...rounds.map((r) => r.startMoney), 1)
    const w = 100 / Math.max(rounds.length - 1, 1)
    return rounds.map((r, i) => ({ x: i * w, y: 36 - (r.startMoney / max) * 30, ...r }))
  }
</script>

{#snippet equipment(id: string | null)}
  {@const name = id && byItem.get(id)}
  {#if name}
    <button class="face eq" title={name} onclick={() => (app.detail = { kind: 'equipment', name })}>
      <img src={asset.equipment(name)} alt={name} />
    </button>
  {:else}
    <span class="face eq slot" title={id ? `未知装备 · ${id}` : '空槽'}>{id ? '?' : ''}</span>
  {/if}
{/snippet}

<div class="page">
  <section class="rec">
    <SectionHeader title="对局记录" tag="{records.length} 局" en="MATCH RECORDS" ontoggle={fold('records')} folded={!shown('records')}>
      {#snippet icon()}<Icon name="history" size={18} />{/snippet}
      {#snippet right()}
        <button class="ghost" class:busy={history.syncing} disabled={history.syncing} onclick={sync} title="读森空岛里的历史战绩，补上结果、最终阵容和花费">
          <span class="spin"><Icon name="refresh" size={14} /></span>{history.syncing ? '正在读取…' : '从森空岛更新'}
        </button>
      {/snippet}
    </SectionHeader>

    {#if shown('records')}
    <div class="fold" transition:slide={sl}>
    {#if records.some((r) => r.skland)}
      <p class="mkdef">编辑阵容时加干员，技能和模组想默认用自己常用的？<button class="ghost" onclick={makeDefaults}>按战绩生成我的默认</button></p>
    {/if}
    {#if history.records && !records.length}
      <p class="empty">还没有记录。助手认到新的一局会自动记下；点「从森空岛更新」，把森空岛里的战绩也补进来。</p>
    {/if}

    <div class="list">
      {#each records as r (r.id)}
        {@const sk = r.skland}
        {@const lo = r.local}
        {@const isOpen = open === r.id}
        <div class="row" class:open={isOpen} class:win={sk?.success}>
          <button class="head" onclick={() => ((open = isOpen ? null : r.id), (confirmDel = null))} oncontextmenu={(ev) => recordMenu(ev, r)} aria-expanded={isOpen}>
            <span class="time term">{when(r.time)}</span>
            <span class="mode">{modeText(r)}</span>
            <span class="strat">{strategyName(sk?.strategyId ?? lo?.strategyId ?? null)}</span>
            <span class="res">
              {#if sk}
                {#if sk.success}<b class="ok">通关</b>{:else}{resultText(sk)}{/if}
              {:else if lo?.lastRound}
                <span class="muted">到第 {lo.lastRound} 回合</span>
              {:else}
                <span class="muted">没有结果</span>
              {/if}
            </span>
            <span class="arrow"><Icon name="arrowDown" size={14} /></span>
          </button>

          {#if isOpen}
            <div class="body" transition:slide={{ duration: 180 }}>
              {#if !sk}
                <p class="note">只有助手的本地记录：结果、最终阵容要「从森空岛更新」后才有。</p>
              {/if}

              <!-- 森空岛给结束时激活的盟约和层数；本地只知道这局开局有哪些盟约（太多，不列），写当时的目标阵容 -->
              {#if sk?.covenants.length}
                <div class="bonds">
                  {#each sk.covenants as c, i (i)}
                    {@const cov = byCov.get(c.id)}
                    {#if cov}
                      <span class="bond" title={cov.hasLayers && c.layer != null ? `${cov.name} ${c.layer} 层` : cov.name}>
                        <BondIcon id={c.id} size={30} on />
                        {#if cov.hasLayers}<i class="term">{c.layer ?? '—'}</i>{/if}
                      </span>
                    {/if}
                  {/each}
                </div>
              {/if}
              {#if lo}
                <dl class="facts">
                  <div><dt>当时的目标</dt><dd>{lo.lineup?.name ?? '没有设目标'}</dd></div>
                  {#if lo.bossId}<div><dt>开局首领</dt><dd>{bossName(lo.bossId)}</dd></div>{/if}
                  {#if lo.bannedOperators.length}<div><dt>本局禁用</dt><dd class="term">{lo.bannedOperators.length} 名</dd></div>{/if}
                </dl>
              {/if}

              {#if sk}
                {@const loose = unassigned(sk)}
                <div class="faces">
                  {#each sk.operators as o, i (i)}
                    {@const op = byChar.get(o.id)}
                    <div class="loadout">
                      {#if op}
                        <button class="face" class:elite={o.elite} title="{op.name}{o.elite ? '（精锐）' : ''}" onclick={() => (app.detail = { kind: 'operator', name: op.name })}>
                          <img src={asset.operator(op.name)} alt={op.name} />
                        </button>
                      {:else}
                        <span class="face slot" title="未知干员 · {o.id}">?</span>
                      {/if}
                      {#if o.equipment}
                        {@const count = op?.equipSlots[o.elite ? 'elite' : 'normal'] ?? 0}
                        <div class="slots">
                          {#each Array(Math.max(count, o.equipment.length)) as _, j}
                            {@render equipment(o.equipment[j] ?? null)}
                          {/each}
                        </div>
                      {/if}
                    </div>
                  {/each}
                </div>
                {#if loose.length}
                  <div class="faces loose">
                    <span>未注明干员</span>
                    {#each loose as id}{@render equipment(id)}{/each}
                  </div>
                {/if}
                <dl class="facts">
                  <div><dt>花费资金</dt><dd class="term">{sk.coinSpent ?? '—'}</dd></div>
                  <div><dt>击倒</dt><dd class="term">{sk.kills ?? '—'}</dd></div>
                  <div><dt>用时</dt><dd class="term">{durationText(durationMs(sk))}</dd></div>
                  <div class="wide">
                    <dt>首领</dt>
                    <dd>{sk.bosses.length ? sk.bosses.map(bossText).join('、') : sk.bossesRecorded ? '未登场' : '—'}</dd>
                  </div>
                </dl>
              {/if}

              {#if lo?.rounds.length}
                {@const pts = curve(lo.rounds)}
                <div class="money">
                  <span class="lbl">每回合起始资金</span>
                  <svg viewBox="-4 0 108 44" preserveAspectRatio="none" aria-hidden="true">
                    <polyline points={pts.map((p) => `${p.x},${p.y}`).join(' ')} />
                  </svg>
                  <div class="ticks">
                    {#each pts as p (p.round)}<span title="第 {p.round} 回合"><b class="term">{p.startMoney}</b></span>{/each}
                  </div>
                </div>
              {/if}

              <div class="acts">
                {#if sk || lo?.lineup}
                  <button class="ghost" onclick={() => toLineup(r)}><Icon name="add" size={14} />生成阵容</button>
                {/if}
                <span class="sp"></span>
                <button class="ghost danger" class:armed={confirmDel === r.id} onclick={() => del(r.id)}>
                  <Icon name="trash" size={14} />{confirmDel === r.id ? '再点一次删除' : '删除'}
                </button>
              </div>
            </div>
          {/if}
        </div>
      {/each}
    </div>
    </div>
    {/if}
  </section>

  <section class="stats">
    <SectionHeader title="战绩统计" tag="{s.total} 局有结果" en="STATISTICS" ontoggle={fold('stats')} folded={!shown('stats')}>
      {#snippet icon()}<Icon name="chart" size={18} />{/snippet}
    </SectionHeader>
    {#if shown('stats')}
    <div class="fold" transition:slide={sl}>
    <div class="filters">
      <Seg items={[{ id: 'all', label: '全部' }, { id: 'MULTI', label: '联机' }, { id: 'SINGLE', label: '单人' }]} value={mode} onchange={(v) => (mode = v)} />
      <Seg items={[{ id: '7', label: '近 7 天' }, { id: '30', label: '近 30 天' }, { id: 'all', label: '全部时间' }]} value={range} onchange={(v) => (range = v)} />
    </div>

    {#if !s.total}
      <p class="empty">没有带结果的对局。统计只算对上了森空岛战绩的局。</p>
    {:else}
      <div class="kpis">
        <div><b class="term">{s.total}</b><span>总场次</span></div>
        <div><b class="term ok">{pct(s.wins, s.total)}</b><span>完成率</span></div>
        <div><b class="term">{s.bossKills ?? '—'}</b><span>首领击杀</span><small>其中隐秘 {s.hiddenKills ?? '—'}</small></div>
        <div title={durationText(s.durationMs)}>
          <b class="term">{duration.value}</b>
          <span>游戏时长</span>
          {#if duration.unit}<small>{duration.unit}</small>{/if}
        </div>
      </div>
      {#if coverage}<p class="coverage">仅计已知数据 · {coverage}</p>{/if}

      {#if s.trend.length}
      <button class="h5" class:folded={!shown('trend')} onclick={fold('trend')} aria-expanded={shown('trend')}>最近 {s.trend.length} 局到达回合 <small>亮色为通关</small><Icon name="arrowDown" size={13} /></button>
      {#if shown('trend')}
      <div class="trend" role="img" aria-label="最近对局到达的回合">
        {#each s.trend as t (t.id)}
          <span class="round-bar" class:ok={t.success} style:height="{(Math.max(t.passRound!, 0.5) / 15) * 100}%" title="{when(recordTime(t))} · {resultText(t)}"></span>
        {/each}
      </div>
      {/if}
      {/if}

      {#if s.strategies.length}
      <button class="h5" class:folded={!shown('strats')} onclick={fold('strats')} aria-expanded={shown('strats')}>策略<small>{s.strategies.length} 种</small><Icon name="arrowDown" size={13} /></button>
      {#if shown('strats')}
      <div class="strats">
        {#each s.strategies as g (g.id)}
          <div class="srow">
            <img src={asset.strategy(g.id)} alt="" />
            <span class="sname">{strategyName(g.id)}</span>
            <span class="meter"><i style:width={pct(g.wins, g.n)}></i></span>
            <span class="num term">{g.n} 局 · {pct(g.wins, g.n)}</span>
          </div>
        {/each}
      </div>
      {/if}
      {/if}

      {#if s.covenants.length}
        <button class="h5" class:folded={!shown('covs')} onclick={fold('covs')} aria-expanded={shown('covs')}>常用盟约 <small>叠层局数 · 最高层数</small><Icon name="arrowDown" size={13} /></button>
        {#if shown('covs')}
        <div class="covs">
          {#each s.covenants as g (g.id)}
            {@const cov = app.catalog.covenants.find((c) => c.id === g.id)}
            {#if cov}
              <button
                class="covc"
                onclick={() => (app.detail = { kind: 'covenant', id: g.id })}
                title="{cov.name}：{g.n} 局 · 胜率 {pct(g.wins, g.n)} · 最高 {g.bestLayer} 层">
                <BondIcon id={g.id} size={36} on asButton={false} />
                <b class="cnt term">{g.n}<small> 场</small></b>
                <span class="cn">{cov.name}</span>
                <span class="cs">最高 <b class="term">{g.bestLayer}</b></span>
              </button>
            {/if}
          {/each}
        </div>
        {/if}
      {/if}

      {#if layer.options.length}
        <div class="h5row">
          <button class="h5" class:folded={!shown('layer')} onclick={fold('layer')} aria-expanded={shown('layer')}>近 {layer.points.length} 场叠层 <small>{avgLabel}</small><Icon name="arrowDown" size={13} /></button>
          {#if shown('layer')}
            <button class="fbtn" class:on={layerCov !== 'all'} onclick={openLayerFilter} aria-haspopup="dialog">{layerLabel}<Icon name="arrowDown" size={11} /></button>
          {/if}
        </div>
        {#if shown('layer')}
        <div class="lchart" role="img" aria-label="最近 {layer.points.length} 场叠层，{avgLabel}">
          <div class="lplot">
            <svg class="lline" viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true">
              {#if layer.average !== null}<line class="lavg" x1="0" x2="100" y1={chart.avgY} y2={chart.avgY} />{/if}
              {#each chart.lines as line}
                <polygon class="larea" points="{line.first},100 {line.path} {line.last},100" />
                <polyline points={line.path} />
              {/each}
            </svg>
            {#each chart.points as p, i (i)}
              <span class="lpt" style:left="{p.x}%" style:top="{p.y}%" title={layerTip(p)}>
                {#if p.layer !== null}<span class="ldot"></span>{/if}
                <b class="lval term">{p.layer ?? '—'}</b>
              </span>
            {/each}
          </div>
        </div>
        {/if}
      {/if}

      {#if s.operators.length}
      <button class="h5" class:folded={!shown('ops')} onclick={fold('ops')} aria-expanded={shown('ops')}>常用干员 <small>出场局数 · 出场时通关率</small><Icon name="arrowDown" size={13} /></button>
      {#if shown('ops')}
      <div class="ops">
        {#each s.operators as g (g.id)}
          {@const op = byChar.get(g.id)}
          {#if op}
            <button class="opc" onclick={() => (app.detail = { kind: 'operator', name: op.name })} title={op.name}>
              <img src={asset.operator(op.name)} alt="" />
              <span class="on">{op.name}</span>
              <span class="term">{g.n} · {pct(g.wins, g.n)}</span>
            </button>
          {/if}
        {/each}
      </div>
      {/if}
      {/if}
    {/if}
    </div>
    {/if}

    <dialog bind:this={layerDialog} class="layer-filter" aria-labelledby="layer-filter-title" onclose={onLayerFilterClose}>
      <form method="dialog">
        <header class="dlg-head">
          <h2 id="layer-filter-title">叠层筛选</h2>
          <button class="dlg-x" value="cancel" aria-label="关闭"><Icon name="close" size={16} /></button>
        </header>
        <div class="dlg-body">
          <span class="dlg-label" id="layer-cov-label">盟约</span>
          <div class="covpick" role="group" aria-labelledby="layer-cov-label">
            <button type="button" class="pick all" class:on={layerPick === 'all'} aria-pressed={layerPick === 'all'} onclick={() => (layerPick = 'all')}>全部</button>
            {#each layer.options as id (id)}
              {@const cov = byCov.get(id)}
              {#if cov}
                <button type="button" class="pick" class:on={layerPick === id} aria-pressed={layerPick === id} onclick={() => (layerPick = id)} title={cov.name}>
                  <BondIcon id={id} size={22} on asButton={false} />
                  <span>{cov.name}</span>
                </button>
              {/if}
            {/each}
          </div>
          <p class="lnote">全部盟约取每场最高层数，选定后只看含该盟约的对局。缺失的层数用「—」表示，不计入平均值。</p>
        </div>
        <footer class="dlg-foot">
          <button class="apply" value="apply">确定</button>
        </footer>
      </form>
    </dialog>
  </section>
</div>

<style>
  .page {
    display: flex;
    flex-direction: column;
    gap: 12px;
    padding: 10px 10px 24px;
  }
  section {
    display: flex;
    flex-direction: column;
    gap: 8px;
    min-width: 0;
  }
  /* 侧栏里统计在上；工作台里记录在左、统计在右 */
  .stats {
    order: -1;
  }
  @container (min-width: 860px) {
    .page {
      display: grid;
      grid-template-columns: minmax(0, 1.25fr) minmax(0, 1fr);
      gap: 16px;
      align-items: start;
    }
    /* 两栏各自滚动：统计比窗口高时，不用等左边滚到底（用户 2026-11-12 反馈） */
    .page {
      height: 100%;
      box-sizing: border-box;
      padding-bottom: 10px;
      align-items: stretch;
    }
    .rec,
    .stats {
      min-height: 0;
      max-height: 100%;
      overflow-y: auto;
      padding-right: 4px;
      /* 不写 scrollbar-width：写了 Chromium 就改用系统滚动条（带箭头），全局的细滚动条样式失效 */
    }
    .stats {
      order: 0;
    }
  }
  .ghost {
    display: inline-flex;
    align-items: center;
    gap: 4px;
    font-size: var(--fs-base);
    color: var(--mint);
    padding: 3px 4px;
  }
  .ghost:hover:not(:disabled) {
    color: var(--mint-hi);
  }
  .ghost:disabled {
    color: var(--fg-3);
    cursor: default;
  }
  .spin {
    display: grid;
  }
  .busy .spin {
    animation: spin var(--t-spin) linear infinite;
  }
  @keyframes spin {
    to {
      transform: rotate(360deg);
    }
  }
  .mkdef {
    margin: 0;
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 4px;
    font-size: var(--fs-sm);
    color: var(--fg-3);
  }
  .empty,
  .note {
    margin: 0;
    font-size: var(--fs-base);
    line-height: 1.6;
    color: var(--fg-3);
  }
  .note {
    color: var(--gold);
  }

  /* 记录 */
  .list {
    display: flex;
    flex-direction: column;
    gap: 4px;
  }
  .row {
    background: var(--bg-1);
    box-shadow: inset 0 0 0 1px var(--line-soft);
    border-left: var(--edge) solid var(--bg-4);
  }
  .row.win {
    border-left-color: var(--mint);
  }
  .row.open {
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .head {
    width: 100%;
    display: grid;
    grid-template-columns: auto 1fr auto 14px;
    grid-template-areas: 'time strat res arrow' 'mode mode res arrow';
    column-gap: 10px;
    row-gap: 2px;
    align-items: center;
    padding: 7px 9px;
    text-align: left;
  }
  .head:hover {
    background: var(--bg-2);
  }
  .time {
    grid-area: time;
    font-size: var(--fs-sm);
    color: var(--fg-3);
  }
  .mode {
    grid-area: mode;
    font-size: var(--fs-sm);
    color: var(--fg-3);
  }
  .strat {
    grid-area: strat;
    min-width: 0;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
    font-size: var(--fs-md);
    font-weight: var(--fw-bold);
  }
  .res {
    grid-area: res;
    font-size: var(--fs-base);
    color: var(--fg-2);
    white-space: nowrap;
  }
  .ok {
    color: var(--mint);
  }
  .muted {
    color: var(--fg-4);
  }
  .arrow {
    grid-area: arrow;
    display: grid;
    color: var(--fg-4);
    transition: transform var(--t-mid);
  }
  .open .arrow {
    transform: rotate(180deg);
  }
  .body {
    display: flex;
    flex-direction: column;
    gap: 9px;
    padding: 2px 9px 9px;
  }
  .bonds,
  .faces {
    display: flex;
    flex-wrap: wrap;
    gap: 4px;
  }
  .bond {
    position: relative;
    display: grid;
  }
  .bond i {
    position: absolute;
    right: -3px;
    bottom: -3px;
    font-style: normal;
    font-size: var(--fs-2xs);
    padding: 0 2px;
    color: var(--fg-1);
    background: var(--bg-0);
  }
  .loadout {
    display: flex;
    flex-direction: column;
    align-items: center;
    gap: 3px;
  }
  .slots {
    display: grid;
    grid-template-columns: repeat(2, 18px);
    gap: 2px;
  }
  .slots .eq {
    width: 18px;
    height: 18px;
  }
  .slots .eq img {
    padding: 0;
  }
  .slot {
    display: grid;
    place-items: center;
    color: var(--fg-3);
  }
  .loose {
    align-items: center;
    font-size: var(--fs-sm);
    color: var(--fg-3);
  }
  .face {
    position: relative;
    width: 38px;
    height: 38px;
    box-shadow: 0 0 0 1px var(--line);
    background: var(--bg-2);
  }
  .face img {
    width: 100%;
    height: 100%;
    object-fit: cover;
  }
  .face.eq img {
    object-fit: contain;
    padding: 3px;
  }
  button.face:hover {
    box-shadow: 0 0 0 1px var(--mint);
  }
  /* 精锐：右上角金色三角 */
  .face.elite::after {
    content: '';
    position: absolute;
    right: 0;
    top: 0;
    border: 6px solid transparent;
    border-top-color: var(--gold);
    border-right-color: var(--gold);
  }
  .facts {
    margin: 0;
    display: flex;
    flex-wrap: wrap;
    gap: 6px 16px;
    font-size: var(--fs-base);
  }
  .facts div {
    display: flex;
    gap: 6px;
  }
  .facts .wide {
    flex-basis: 100%;
  }
  dt {
    flex: none;
    color: var(--fg-3);
  }
  dd {
    margin: 0;
  }
  .money .lbl {
    font-size: var(--fs-sm);
    color: var(--fg-3);
  }
  .money svg {
    display: block;
    width: 100%;
    height: 44px;
    overflow: visible;
  }
  .money polyline {
    fill: none;
    stroke: var(--mint);
    stroke-width: 1.5;
    vector-effect: non-scaling-stroke;
  }
  .ticks {
    display: flex;
    justify-content: space-between;
    font-size: var(--fs-xs);
    color: var(--fg-2);
  }
  .acts {
    display: flex;
    align-items: center;
  }
  .sp {
    flex: 1;
  }
  .danger {
    color: var(--fg-3);
  }
  .danger:hover,
  .danger.armed {
    color: var(--red);
  }

  /* 统计 */
  .filters {
    display: flex;
    flex-direction: column;
    gap: 6px;
  }
  .kpis {
    display: grid;
    grid-template-columns: repeat(4, 1fr);
    gap: 4px;
  }
  .kpis div {
    display: flex;
    flex-direction: column;
    align-items: center;
    gap: 2px;
    padding: 8px 2px;
    background: var(--hatch), var(--bg-1);
    box-shadow: inset 0 0 0 1px var(--line-soft);
  }
  .kpis b {
    font-size: var(--fs-2xl);
  }
  .kpis small,
  .coverage {
    margin: 0;
    font-size: var(--fs-2xs);
    color: var(--fg-3);
  }
  .kpis span {
    font-size: var(--fs-xs);
    color: var(--fg-3);
    white-space: nowrap;
  }
  .fold {
    display: flex;
    flex-direction: column;
    gap: 8px;
  }
  .h5 {
    display: flex;
    align-items: center;
    gap: 6px;
    margin: 6px 0 0;
    font-size: var(--fs-base);
    font-weight: var(--fw-bold);
    color: var(--fg-1);
    text-align: left;
  }
  .h5 :global(svg) {
    margin-left: auto;
    color: var(--fg-4);
    transition: transform var(--t-exit);
  }
  .h5.folded :global(svg) {
    transform: rotate(-90deg);
  }
  .h5:hover :global(svg) {
    color: var(--fg-2);
  }
  .h5 small {
    font-weight: var(--fw-base);
    color: var(--fg-4);
    margin-left: 6px;
  }
  .h5row {
    display: flex;
    align-items: center;
    gap: 6px;
    margin: 6px 0 0;
    min-width: 0;
  }
  .h5row .h5 {
    flex: 1;
    min-width: 0;
    margin: 0;
  }
  .fbtn {
    display: inline-flex;
    flex: none;
    align-items: center;
    gap: 3px;
    height: 22px;
    padding: 0 4px 0 7px;
    font-size: var(--fs-sm);
    color: var(--fg-3);
    background: var(--bg-2);
    white-space: nowrap;
  }
  .fbtn:hover,
  .fbtn.on {
    color: var(--fg-1);
    background: var(--bg-3);
  }
  .fbtn.on {
    color: var(--mint);
  }
  .lchart {
    position: relative;
    box-sizing: border-box;
    height: 124px;
    padding: 22px 12px 8px;
    background: var(--bg-1);
    box-shadow: inset 0 0 0 1px var(--line-soft);
  }
  .lplot {
    position: relative;
    height: 100%;
  }
  .lline {
    position: absolute;
    inset: 0;
    width: 100%;
    height: 100%;
    overflow: visible;
    pointer-events: none;
  }
  .lline .larea {
    fill: rgb(var(--mint-rgb) / 0.09);
  }
  .lline polyline {
    fill: none;
    stroke: var(--mint);
    stroke-width: 1.5;
    stroke-linecap: round;
    stroke-linejoin: round;
    vector-effect: non-scaling-stroke;
  }
  .lline .lavg {
    stroke: var(--fg-4);
    stroke-width: 1;
    stroke-dasharray: 3 4;
    vector-effect: non-scaling-stroke;
  }
  .lpt {
    position: absolute;
    width: 0;
    height: 0;
  }
  .ldot {
    position: absolute;
    left: -3px;
    top: -3px;
    width: 6px;
    height: 6px;
    border-radius: 50%;
    background: var(--mint);
    box-shadow: var(--mint-glow);
  }
  .lval {
    position: absolute;
    left: 0;
    bottom: 5px;
    transform: translateX(-50%);
    font-size: var(--fs-2xs);
    font-weight: var(--fw-base);
    color: var(--fg-2);
    white-space: nowrap;
    pointer-events: none;
  }
  .trend {
    display: flex;
    align-items: flex-end;
    gap: 2px;
    height: 56px;
    padding: 0 1px;
    border-bottom: 1px solid var(--line);
  }
  .round-bar {
    flex: 1;
    max-width: 18px;
    background: var(--bg-4);
  }
  .round-bar.ok {
    background: var(--mint);
    box-shadow: var(--mint-glow);
  }
  .strats {
    display: flex;
    flex-direction: column;
    gap: 4px;
  }
  .srow {
    display: grid;
    grid-template-columns: 24px minmax(0, 1fr) 60px auto;
    gap: 8px;
    align-items: center;
    font-size: var(--fs-base);
  }
  .srow img {
    width: 24px;
    height: 24px;
    object-fit: cover;
    box-shadow: 0 0 0 1px var(--line);
  }
  .sname {
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
  }
  .meter {
    height: 4px;
    background: var(--bg-3);
  }
  .meter i {
    display: block;
    height: 100%;
    background: var(--mint);
  }
  .num {
    font-size: var(--fs-sm);
    color: var(--fg-3);
    white-space: nowrap;
  }
  .ops {
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(58px, 1fr));
    gap: 6px;
  }
  .covs {
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(64px, 1fr));
    gap: 6px 4px;
  }
  .covc {
    display: flex;
    flex-direction: column;
    align-items: center;
    gap: 2px;
    min-width: 0;
    text-align: center;
    color: var(--fg-3);
  }
  .covc :global(.disc) {
    transition: transform var(--t-fast) var(--ease-out);
  }
  .covc:hover :global(.disc) {
    transform: scale(1.06);
  }
  .covc .cnt {
    font-size: var(--fs-xl);
    line-height: 1.1;
    color: var(--fg-1);
    white-space: nowrap;
  }
  .cnt small {
    margin-left: 1px;
    font-size: var(--fs-xs);
    font-weight: var(--fw-base);
    color: var(--fg-3);
  }
  .covc .cn {
    max-width: 100%;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
    font-size: var(--fs-sm);
    color: var(--fg-2);
  }
  .covc:hover .cn {
    color: var(--fg-1);
  }
  .covc .cs {
    font-size: var(--fs-2xs);
    color: var(--fg-3);
    white-space: nowrap;
  }
  .covc .cs b {
    font-size: var(--fs-xs);
    color: var(--fg-2);
  }
  .opc {
    display: flex;
    flex-direction: column;
    align-items: center;
    gap: 2px;
    font-size: var(--fs-xs);
    color: var(--fg-3);
  }
  .opc img {
    width: 42px;
    height: 42px;
    object-fit: cover;
    box-shadow: 0 0 0 1px var(--line);
  }
  .opc:hover img {
    box-shadow: 0 0 0 1px var(--mint);
  }
  .opc .on {
    max-width: 100%;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
    font-size: var(--fs-sm);
    color: var(--fg-1);
  }

  .layer-filter {
    box-sizing: border-box;
    width: min(432px, calc(100vw - 24px));
    max-width: calc(100vw - 24px);
    max-height: min(84dvh, 700px);
    padding: 0;
    border: 0;
    overflow-y: auto;
    color: var(--fg-1);
    font: inherit;
    background: var(--noise), linear-gradient(180deg, var(--sheet-top), var(--sheet-bottom) 160px);
    box-shadow:
      inset 0 0 0 1px var(--line-strong),
      0 16px 40px rgb(var(--shade-rgb) / 0.6);
  }
  .layer-filter::backdrop {
    background: var(--scrim-strong);
    overflow: hidden;
    overscroll-behavior: contain;
  }
  .layer-filter:modal {
    overscroll-behavior: contain;
  }
  .layer-filter form {
    display: flex;
    flex-direction: column;
    min-height: 0;
  }
  .dlg-head {
    display: flex;
    align-items: center;
    gap: 8px;
    padding: 14px 14px 6px;
  }
  .dlg-head h2 {
    margin: 0;
    font-size: var(--fs-2xl);
  }
  .dlg-x {
    display: grid;
    place-items: center;
    width: 26px;
    height: 26px;
    margin-left: auto;
    color: var(--fg-3);
  }
  .dlg-x:hover {
    color: var(--fg-1);
    background: var(--bg-4);
  }
  .dlg-body {
    padding: 0 14px 10px;
  }
  .dlg-label {
    display: block;
    margin: 6px 0;
    font-size: var(--fs-sm);
    color: var(--fg-3);
  }
  .covpick {
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(82px, 1fr));
    gap: 6px;
  }
  .pick {
    display: flex;
    align-items: center;
    gap: 5px;
    min-width: 0;
    min-height: 34px;
    padding: 4px 7px;
    font-size: var(--fs-base);
    color: var(--fg-2);
    text-align: left;
    background: var(--bg-1);
    box-shadow: inset 0 0 0 1px var(--line-soft);
  }
  .pick > span:last-child {
    min-width: 0;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
  }
  .pick.all {
    justify-content: center;
  }
  .pick:hover {
    color: var(--fg-1);
  }
  .pick.on {
    color: var(--fg-1);
    background: var(--bg-3);
    box-shadow: inset 0 0 0 1px var(--mint);
  }
  .lnote {
    margin: 10px 0 0;
    font-size: var(--fs-sm);
    line-height: 1.5;
    color: var(--fg-3);
  }
  .dlg-foot {
    padding: 10px 14px 14px;
  }
  .apply {
    width: 100%;
    height: 36px;
    font-size: var(--fs-md);
    font-weight: var(--fw-bold);
    color: var(--mint-ink);
    background: var(--mint);
  }
  .apply:hover {
    background: var(--mint-hi);
  }
</style>
