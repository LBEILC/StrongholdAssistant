<script lang="ts">
  import { app } from '../lib/state.svelte'
  import { tick, untrack } from 'svelte'
  import { matchLineups, showTarget } from '../lib/matchLineups.svelte'
  import { asset } from '../lib/assets'
  import OpTile from './OpTile.svelte'
  import type { Lineup } from '../lib/api'
  let { compact = false }: { compact?: boolean } = $props()
  const plan = $derived(matchLineups.plan)
  const fits = $derived(matchLineups.ranked.filter((x) => x.fit))
  let kind = $state<'core' | 'extra'>('core')
  let choice = $state('')
  let more = $state(false)
  let all = $state(false)
  const busy = $derived(app.starterSaving)
  // 已有目标时，回到目标页先看进度。我的阵容和本局页仍直接展示推荐。
  let folded = $state(untrack(() => !compact && !!app.target && (app.workbench || app.lineupView === 'target')))
  let title: HTMLButtonElement
  let detailFrom: HTMLButtonElement | undefined
  async function inspect(e: MouseEvent, name: string) {
    detailFrom = e.currentTarget as HTMLButtonElement
    app.detail = { kind: 'operator', name }
    await tick()
    document.querySelector<HTMLButtonElement>('.sheet .bar .x')?.focus({ preventScroll: true })
  }
  $effect(() => {
    if (!app.detail && detailFrom) {
      const back = detailFrom.isConnected ? detailFrom : title
      back.focus({ preventScroll: true })
      detailFrom = undefined
    }
  })
  const availableKinds = $derived(plan.bonds.filter((b) => b.c.kind === kind))
  const list = $derived(availableKinds.length ? availableKinds : plan.bonds)
  const active = $derived(list.find((b) => b.c.id === choice) ?? list[0])
  const head = $derived(more ? list : list.slice(0, 3))
  const shown = $derived(!more && active && !head.includes(active) ? [...head.slice(0, 2), active] : head)
  const sample = $derived(active?.ops.slice(0, active.need) ?? [])
  const existing = $derived(
    fits
      .map((r) => r.l)
      .find(
        (l) =>
          l.goals.length === 1 &&
          l.goals[0].id === active?.c.id &&
          l.goals[0].level === 1 &&
          !l.stages?.length &&
          !l.groups?.length &&
          l.members.length === sample.length &&
          sample.every((o) => l.members.some((m) => m.name === o.name)) &&
          l.name === active?.c.name + ' · 起步',
      ),
  )
  function select(id: string) {
    app.setTarget(id)
    folded = true
    showTarget()
  }
  async function start(e: MouseEvent) {
    if (busy || !active?.canStart) return
    if (existing) {
      select(existing.id)
      return
    }
    const draft: Lineup = {
      id: '',
      name: active.c.name + ' · 起步',
      goals: [{ id: active.c.id, level: 1 }],
      members: sample.map((o) => ({ name: o.name })),
      equipment: [],
      strategyId: null,
      source: 'user',
      updatedAt: new Date().toISOString(),
    }
    const button = e.currentTarget as HTMLButtonElement
    const stillHere = () => button.isConnected && !app.detail && !app.editing && !app.importOpen && !app.settingsOpen
    try {
      if (await app.createStarter(draft, stillHere)) {
        folded = true
        await showTarget()
      }
    } catch (error) {
      app.showToast((error as Error).message, true)
    } finally {
      await tick()
      if (title && document.activeElement === document.body) (button.isConnected && !button.disabled ? button : title).focus()
    }
  }
</script>

<div class="match-starters">
  <div class="bar">
    <button bind:this={title} class="title" onclick={() => (folded = !folded)} aria-expanded={!folded}
      >本局适配 <span>{folded ? '展开' : '收起'}</span></button
    >
    {#if plan.ready}
      <div class="tabs">
        {#each ['core', 'extra'] as k}
          <button
            class:on={active?.c.kind === k}
            aria-pressed={active?.c.kind === k}
            disabled={busy || !plan.bonds.some((b) => b.c.kind === k)}
            onclick={() => {
              kind = k === 'core' ? 'core' : 'extra'
              choice = ''
              more = false
              all = false
              folded = false
            }}>{k === 'core' ? '核心' : '附加'}</button
          >
        {/each}
      </div>
    {/if}
  </div>
  {#if !folded && !plan.ready}
    <p>{app.preview || !app.screenshot ? '暂无本局盟约，暂时无法推荐阵容' : '尚未读到本局盟约。请打开游戏里的「对局详情」，在「本局」重新识别。'}</p>
  {:else if !folded && active}
    {#if plan.partial}<p class="warn">盟约或禁用信息不全，暂按已知名单推荐。</p>{/if}
    {#if !compact && fits.length}
      <div class="saved">
        {#each fits.slice(0, 2) as item (item.l.id)}
          <button class="existing" disabled={busy || app.target?.id === item.l.id} onclick={() => select(item.l.id)} title={item.l.name}>
            <span>{item.l.name}</span><b>{app.target?.id === item.l.id ? '当前目标' : '设为目标'}</b>
          </button>
        {/each}
      </div>
    {/if}
    <div class="choices">
      {#each shown as b (b.c.id)}
        <button
          class:on={b === active}
          class:limit={b.inc || !b.possible}
          disabled={busy}
          aria-pressed={b === active}
          onclick={() => {
            choice = b.c.id
            all = false
          }}
          title={b.c.name + ' · ' + (b.inc ? '阵容不完整 · ' : '') + b.ops.length + ' 人候选，首档需 ' + b.need + ' 人'}
        >
          <i class="glyph" style:--img={'url(' + asset.bond(b.c.id) + ')'}></i>
          <span>{b.c.name}</span><small>{b.ops.length}</small>
        </button>
      {/each}
    </div>
    <div class="bar">
      <p class:warn={active.inc || !active.possible}>
        {active.inc ? '不完整 · ' : ''}候选 {active.ops.length} 人 · 首档需 {active.need} 人
      </p>
      {#if list.length > 3}<button class="link" onclick={() => (more = !more)}>{more ? '收起盟约' : '全部 ' + list.length + ' 个'}</button
        >{/if}
    </div>
    <div class="tiles">
      {#each all ? active.ops : active.ops.slice(0, Math.max(active.need, 5)) as o (o.name)}
        <OpTile name={o.name} size={42} tier onclick={(e) => inspect(e, o.name)} />
      {/each}
      {#if active.ops.length > Math.max(active.need, 5)}
        <button class="link" onclick={() => (all = !all)}>{all ? '收起' : '更多 +' + (active.ops.length - Math.max(active.need, 5))}</button
        >
      {/if}
    </div>
    {#if active.canStart}
      <div class="bar foot">
        <p>{existing ? '已保存「' + existing.name + '」' : '选前 ' + active.need + ' 人组成「' + active.c.name + ' · 起步」'}</p>
        <button class="start" disabled={busy || (!!existing && existing.id === app.target?.id)} onclick={start}>
          {busy ? '保存中…' : existing ? (existing.id === app.target?.id ? '当前目标' : '设为目标') : '新建并设为目标'}
        </button>
      </div>
    {:else}
      <p class="warn">{active.blocked ? '该核心盟约阵容不完整，不能设为目标。可单独选取未被禁用的干员。' : '候选人数不足，无法凑齐首档。'}</p>
    {/if}
    <details>
      <summary>排序依据</summary>
      优先推荐能凑齐首档的完整盟约，再看有多少人可替换。只计可招募的干员，自选干员须在本局确认。优先选兼顾多个完整盟约的干员，同等条件下低阶优先。已保存的阵容还会检查各阶段的名单、分组和适用条件。
    </details>
  {/if}
</div>

<style>
  .match-starters {
    min-width: 0;
    display: grid;
    grid-template-columns: minmax(0, 1fr);
    gap: 7px;
    padding: 10px;
    background: linear-gradient(115deg, var(--mint-tint), transparent 70%), var(--bg-2);
    border-left: 2px solid var(--mint);
    border-radius: 4px;
    margin-bottom: 8px;
  }
  .bar,
  .tabs,
  .tiles,
  .choices button,
  .existing {
    display: flex;
    align-items: center;
    gap: 5px;
  }
  .bar,
  .existing {
    justify-content: space-between;
  }
  .title {
    font-size: var(--fs-base);
    color: var(--fg-1);
    font-weight: var(--fw-bold);
  }
  p,
  details,
  .title span,
  .link {
    color: var(--fg-3);
    font-size: var(--fs-xs);
    line-height: 1.55;
    margin: 0;
    font-weight: 400;
  }
  summary {
    cursor: pointer;
    width: fit-content;
  }
  .tabs button,
  .choices button,
  .existing,
  .start {
    color: var(--fg-2);
    font-size: var(--fs-sm);
    background: var(--bg-1);
    border: 1px solid var(--line);
    border-radius: 4px;
    padding: 4px 7px;
    min-width: 0;
  }
  .choices {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(min(100%, 81px), 1fr));
    gap: 4px;
  }
  .choices button {
    font-size: var(--fs-xs);
    padding: 6px 3px;
    gap: 2px;
  }
  .glyph {
    width: 16px;
    height: 16px;
    flex: none;
    background: currentColor;
    mask: var(--img) center / contain no-repeat;
  }
  .limit .glyph {
    color: var(--gold);
  }
  .choices span,
  .existing span {
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
  }
  .choices small {
    margin-left: auto;
    font-variant-numeric: tabular-nums;
  }
  .saved {
    display: grid;
    gap: 4px;
    grid-template-columns: minmax(0, 1fr);
  }
  .existing b,
  .link,
  .tabs .on,
  .choices .on {
    color: var(--mint);
  }
  .existing b,
  .start,
  .link {
    flex: none;
    font-size: var(--fs-xs);
  }
  .tabs .on,
  .choices .on,
  .choices button:hover,
  .existing:hover {
    background: var(--mint-tint);
    border-color: var(--mint-lo);
  }
  .warn,
  .limit small {
    color: var(--gold);
  }
  .tiles {
    flex-wrap: wrap;
    gap: 6px;
  }
  .start {
    background: var(--mint);
    color: var(--mint-ink);
    font-weight: var(--fw-bold);
    border: 0;
    padding: 6px 9px;
  }
  .foot {
    border-top: 1px solid var(--line);
    padding-top: 7px;
  }
  button:disabled {
    opacity: 0.72;
    cursor: default;
  }
</style>
