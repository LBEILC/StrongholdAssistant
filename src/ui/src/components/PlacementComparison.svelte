<script lang="ts">
  import type { PlacementPlan, PlacementPreview } from '../lib/api'
  import { layerGain } from '../lib/placement'
  import { app } from '../lib/state.svelte'

  let { plan, round, targets, manual, preview, known, participants }: {
    plan: PlacementPlan | null
    round: number | null
    targets: string[]
    manual: boolean
    preview: PlacementPreview | null
    known: number
    participants: number
  } = $props()

  const now = $derived(plan?.current ?? null)
  const rec = $derived(plan?.recommended ?? null)
  const trial = $derived(preview?.error ? null : preview?.outcome ?? null)
  const bar = $derived(new Map(app.match.covenantBar?.map(x => [x.id, x])))
  const name = (id: string) => app.cov(id)?.name ?? id
  // 先列阶段目标，再列模拟器实际返回的盟约和本局已读层数，不能用某一列决定其他列的可见性。
  const ids = $derived([...new Set([
    ...targets,
    ...[now, rec, trial].flatMap(x => x?.layers.map(l => l.covenant) ?? []),
    ...bar.keys(),
  ])].filter(id => app.cov(id)?.hasLayers !== false))
  const assumptions = $derived([...new Set([...(plan?.assumptions ?? []), ...(preview?.assumptions ?? [])])])
  const worst = $derived(rec && rec.streams.length > 1 ? rec.streams.reduce((a, x) => x.leaked > a.leaked ? x : a) : null)
</script>

{#if manual}
  <div class="preview-status" class:error={preview && !trial} role="status" data-state={!preview ? 'pending' : trial ? 'ready' : 'error'}>
    {#if !preview}正在推演…
    {:else if trial}推演预计漏 <b class="preview-leaked">{trial.leaked}</b> 只
    {:else}{preview.error || '暂时无法估算这次摆法'}{/if}
  </div>
{/if}
<p>本回合预计增量 · {targets.length ? `阶段目标为${targets.map(name).join('、')}` : '不限盟约，估算可叠层项'}</p>
{#if ids.length || now || rec || trial}
  <table aria-label="本局已有层数与本回合预计增量">
    <thead>
      <tr><th>盟约</th><th>本局已有</th><th>现在</th><th>推荐</th>{#if manual}<th class="trial">推演</th>{/if}</tr>
    </thead>
    <tbody>
      {#each ids as id (id)}
        {@const seen = bar.get(id)}
        {@const old = seen?.round == null || round == null || seen.round !== round}
        <tr data-covenant={id}>
          <th scope="row">{name(id)}</th>
          <td class:old={old && seen?.layers != null}>
            {seen?.layers ?? '未读到'}
            {#if old && seen?.layers != null}
              <small>{seen.round == null ? '回合未知' : `第${seen.round}回合`}</small>
            {/if}
          </td>
          <td class:gain={now?.layers.some(x => x.covenant === id)}>{layerGain(now, id)}</td>
          <td class:gain={rec?.layers.some(x => x.covenant === id)}>{layerGain(rec, id)}</td>
          {#if manual}
            <td class="trial preview-layer" class:gain={trial?.layers.some(x => x.covenant === id)}>{trial ? layerGain(trial, id) : '—'}</td>
          {/if}
        </tr>
      {/each}
    </tbody>
    <tfoot>
      <tr>
        <th scope="row" colspan="2">预计漏怪（只）</th>
        <td>{now?.leaked ?? '未估算'}</td>
        <td>{rec?.leaked ?? '未估算'}</td>
        {#if manual}<td class="trial">{trial?.leaked ?? '—'}</td>{/if}
      </tr>
    </tfoot>
  </table>
{/if}
{#if !ids.length || !(now?.layers.length || rec?.layers.length || trial?.layers.length)}
  <p>暂无本回合叠层估算</p>
{/if}
{#if plan}
  <p>
    现在的摆法{known === 0 ? '自动估算朝向' : known === participants ? '沿用实况朝向' : '保留已知朝向，其余自动估算'}。
    {#if plan.guessed}{plan.guessed} 格待确认，按首选算。{/if}
    {#if plan.skipped.length}{plan.skipped.length} 格未参与模拟。{/if}
    漏怪数是模拟均值，漏 0 只也可能失守。
  </p>
  {#if assumptions.length || rec}
    <details>
      <summary>模拟依据{rec ? ` · 本回合约 ${rec.enemies} 只敌人` : ''}</summary>
      {#if worst}<p>推荐摆法最坏情况 · {worst.label}（{Math.round(worst.chance * 100)}%）漏 {worst.leaked} 只</p>{/if}
      {#each assumptions as text}<p>{text}</p>{/each}
    </details>
  {/if}
{/if}

<style>
  table {
    border-collapse: collapse;
    font-size: var(--fs-xs);
    color: var(--fg-3);
    line-height: 1.4;
    text-align: center;
    font-variant-numeric: tabular-nums;
  }
  td, th {
    padding: 4px 2px;
    font-weight: normal;
    overflow-wrap: anywhere;
    border-bottom: 1px solid var(--line-soft);
  }
  th:first-child { text-align: left; color: var(--fg-1); }
  td:nth-child(2) { color: var(--fg-2); }
  td.old, .error { color: var(--gold); }
  small { display: block; font-size: var(--fs-2xs); }
  .gain, tfoot td { color: var(--fg-1); font-weight: var(--fw-semi); }
  .trial { background: var(--mint-tint); }
  th.trial, .trial.gain, tfoot .trial, .preview-status:not(.error) { color: var(--mint); }
  .preview-status { font-weight: var(--fw-semi); }
  p, details { margin: 0; font-size: var(--fs-xs); color: var(--fg-3); }
  summary { cursor: pointer; color: var(--fg-2); }
</style>
