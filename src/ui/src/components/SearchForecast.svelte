<script lang="ts">
  import { app } from '../lib/state.svelte'
  import { field } from '../lib/field.svelte'
  import { firstCovenant, searchPool, pct, forecastLevel } from '../lib/forecast.svelte'
  import BondIcon from './BondIcon.svelte'
  import OpTile from './OpTile.svelte'
  import Icon from './Icon.svelte'

  // 定向检索预测（SA-37）：放在干员、伊桑、寻呼模块 / 简易通讯机的详情里，默认收起，标题行就能看到盟约和人数
  // operator：这名干员的第一盟约（寻呼模块、简易通讯机装给他时）；ethan：售出伊桑；item：先挑一名本局有的干员
  let { mode, name, onpick }: { mode: 'operator' | 'ethan' | 'item'; name?: string; onpick: (name: string) => void } = $props()

  const open = $derived(!!app.folded['detail.search'])
  // 读到商店等级就跟着读到的，没读到用手选的
  $effect(() => {
    const read = app.match.economy?.level
    if (read) forecastLevel.value = read
  })
  const readLevel = $derived(app.match.economy?.level ?? null)
  const level = $derived(forecastLevel.value)

  // 本局有的人（没卖的）；没有场上记录时退回目标阵容的干员
  const owned = $derived.by(() => {
    const r = (field.state?.roster ?? []).filter((x) => !x.sold).map((x) => x.operator)
    return [...new Set(r.length ? r : (app.active?.members.map((m) => m.name) ?? []))]
  })
  let chosen = $state<string | null>(null)
  const subject = $derived(mode === 'operator' ? name! : mode === 'item' ? (chosen ?? owned[0] ?? null) : null)

  // 伊桑：本局有的人里人数最多的盟约（同名只算一人），可以点别的盟约改看
  const counts = $derived.by(() => {
    const m = new Map<string, number>()
    for (const n of owned) for (const c of [...app.op(n).core, ...app.op(n).extra]) m.set(c, (m.get(c) ?? 0) + 1)
    return [...m].sort((a, b) => b[1] - a[1])
  })
  let ethanCov = $state<string | null>(null)
  const cov = $derived(mode === 'ethan' ? (ethanCov ?? counts[0]?.[0] ?? app.catalog.covenants.find((c) => c.kind === 'core')!.id) : subject ? firstCovenant(app.op(subject)) : null)
  const pool = $derived(cov ? searchPool(cov, level, mode === 'ethan' ? '伊桑' : undefined) : [])
  const n = $derived(pool.length)
  const summary = $derived(!cov ? '本局暂无干员' : n ? `${app.cov(cov).name} · 可出 ${n} 人` : `${app.cov(cov).name} · 无人可出`)
</script>

<div class="fc">
  <button class="fh" aria-expanded={open} onclick={() => app.toggleFold('detail.search')}>
    <span class="tt">定向检索</span>
    <span class="sm">{summary}</span>
    <span class="chev" class:open><Icon name="arrowDown" size={12} /></span>
  </button>
  {#if open}
    <div class="lvl">
      <span class="cl">调度中心</span>
      {#each [1, 2, 3, 4, 5, 6] as lv (lv)}
        <button class="lv" class:on={level === lv} onclick={() => (forecastLevel.value = lv)}>{lv}</button>
      {/each}
      <span class="src">{readLevel ? `已读到 ${readLevel} 级` : '未读到等级，请手动选择'}</span>
    </div>
    {#if mode === 'item'}
      <div class="pick">
        <span class="cl">装给</span>
        {#each owned as o (o)}
          <button class="who" class:on={subject === o} title={o} onclick={() => (chosen = o)}><OpTile name={o} size={28} showName={false} menu={false} /></button>
        {:else}
          <span class="muted">本局暂无干员，也可在干员详情中查看</span>
        {/each}
      </div>
    {:else if mode === 'ethan'}
      <div class="pick">
        <span class="cl">人数最多</span>
        {#each (counts.length ? counts : app.catalog.covenants.map((c) => [c.id, 0] as [string, number])) as [id, k] (id)}
          <button class="bc" class:on={cov === id} onclick={() => (ethanCov = id)}><BondIcon {id} size={16} on={cov === id} />{app.cov(id).name}{#if k}<b>{k}</b>{/if}</button>
        {/each}
      </div>
    {/if}
    {#if cov}
      {#if mode !== 'ethan' && subject}
        <p class="rule">按「{subject}」的第一盟约<BondIcon id={cov} size={14} on />{app.cov(cov).name}检索</p>
      {/if}
      {#if n}
        {#if mode === 'ethan'}
          <div class="row"><span class="it">售出伊桑</span><span>随机获得 1 名，每人约 {pct(1 / n)}；不会获得伊桑自己</span></div>
        {:else}
          <div class="row"><span class="it">寻呼模块</span><span>{n <= 3 ? `${n} 人全部出现，任选 1 名` : `${n} 人中出现 3 名任选 1，每人出现约 ${pct(3 / n)}`}</span></div>
          <div class="row"><span class="it">简易通讯机</span><span>随机获得 1 名，每人约 {pct(1 / n)}；进阶版获得 2 名</span></div>
        {/if}
        <div class="pool">
          {#each pool as o (o.name)}
            <OpTile name={o.name} size={30} tier onclick={() => onpick(o.name)} />
          {/each}
        </div>
      {:else}
        <p class="rule">未找到符合条件的干员，将获得同名干员{subject ? `「${subject}」` : ''}，不受等级限制</p>
      {/if}
      <p class="foot">只算不高于调度中心等级、本局未禁用、可招募的干员；自选干员只算本局选了的。概率按每人等可能估算，仅供参考</p>
    {/if}
  {/if}
</div>

<style>
  .fc {
    padding: 6px 8px;
    border: 1px dashed var(--line);
  }
  .fh {
    display: flex;
    align-items: baseline;
    gap: 8px;
    width: 100%;
    text-align: left;
  }
  .tt {
    flex: none;
    min-width: 4.2em;
    font-size: var(--fs-sm);
    font-weight: var(--fw-bold);
    color: var(--fg-1);
  }
  .sm {
    flex: 1;
    font-size: var(--fs-sm);
    color: var(--fg-3);
  }
  .chev {
    display: inline-flex;
    color: var(--fg-4);
    transition: transform var(--t-fast);
  }
  .chev.open {
    transform: rotate(180deg);
  }
  .lvl,
  .pick {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 4px;
    margin-top: 8px;
  }
  .cl {
    margin-right: 4px;
    font-size: var(--fs-sm);
    color: var(--fg-3);
  }
  .lv {
    width: 24px;
    height: 22px;
    font-family: var(--font-term);
    font-size: var(--fs-sm);
    color: var(--fg-2);
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .lv.on {
    color: var(--mint-ink);
    background: var(--mint);
    box-shadow: none;
  }
  .src {
    margin-left: 4px;
    font-size: var(--fs-xs);
    color: var(--fg-4);
  }
  .who {
    display: inline-flex;
    outline: 2px solid transparent;
    outline-offset: 1px;
  }
  .who.on {
    outline-color: var(--mint);
  }
  .bc {
    display: inline-flex;
    align-items: center;
    gap: 3px;
    height: 22px;
    padding: 0 6px 0 3px;
    font-size: var(--fs-sm);
    color: var(--fg-3);
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .bc.on {
    color: var(--fg-1);
    box-shadow: inset 0 0 0 1px var(--mint);
  }
  .bc b {
    font-family: var(--font-term);
    color: var(--mint);
  }
  .rule {
    display: flex;
    align-items: center;
    gap: 3px;
    margin: 8px 0 0;
    font-size: var(--fs-sm);
    color: var(--fg-2);
  }
  .row {
    display: flex;
    gap: 8px;
    margin-top: 6px;
    font-size: var(--fs-sm);
    color: var(--fg-2);
  }
  .it {
    flex: none;
    min-width: 5.5em;
    color: var(--gold);
  }
  .pool {
    display: flex;
    flex-wrap: wrap;
    gap: 3px;
    margin-top: 8px;
  }
  .muted,
  .foot {
    font-size: var(--fs-xs);
    color: var(--fg-4);
  }
  .foot {
    margin: 8px 0 0;
  }
</style>
