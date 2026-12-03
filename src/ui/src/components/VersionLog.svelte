<script module lang="ts">
  import { gameVersions } from '../lib/game-versions'
  // 哪几张版本卡展开放在模块里：切走顶栏标签页再回来还是原样（SA-31）
  let open = $state<Record<string, boolean>>({ [gameVersions[0].client]: true })
</script>

<script lang="ts">
  import { app } from '../lib/state.svelte'
  import { asset } from '../lib/assets'
  import { CATALOGS, opChanges, summary, diffCount, plain } from '../lib/game-versions'
  import type { CovenantTier, FieldChange } from '../lib/share-version'
  import BondIcon from './BondIcon.svelte'
  import GameText from './GameText.svelte'
  import Icon from './Icon.svelte'
  import TierBadge from './TierBadge.svelte'

  // 图鉴「版本」（434）：每个游戏版本一张卡，新的在前、最新的默认展开。
  // 改动一律「旧 → 新」：短的（数值、档位）同一行，长的（效果文字）上下两行，新文字里变了的数字高亮
  const covs = (list: string[]) => list.join(' · ') || '无'
  const short = (f: FieldChange) => f.from.length + f.to.length <= 24 && !/\n/.test(f.from + f.to)
  /** 盟约只列变了的那几档 */
  const tierDiff = (from: CovenantTier[], to: CovenantTier[]) =>
    Array.from({ length: Math.max(from.length, to.length) }, (_, i) => ({ i, a: from[i], b: to[i] })).filter(
      (x) => x.a?.condition !== x.b?.condition || x.a?.text !== x.b?.text,
    )
  const showOp = (name: string) => app.pushDetail({ kind: 'operator', name })
</script>

{#snippet ops(names: string[], gone = false)}
  <div class="ops">
    {#each names as n (n)}
      <button class="op" class:gone onclick={() => showOp(n)} title="看 {n} 的详情">
        <img src={asset.operator(n)} alt="" loading="lazy" />
        <span>{n}</span>
      </button>
    {/each}
  </div>
{/snippet}

{#snippet diff(from: string, to: string)}
  <div class="diff">
    <s><GameText text={plain(from) || '无'} /></s>
    <span><GameText text={plain(to) || '无'} compare={plain(from)} /></span>
  </div>
{/snippet}

<p class="note">每次游戏更新后卫戍协议的数据改动，从 {gameVersions.at(-1)!.client} 开始记。改动写成「旧 → 新」，新文字里变了的数字高亮。</p>

{#each gameVersions as v, vi (v.client)}
  {@const c = v.changes}
  {#if c}
    <section class="ver" class:open={open[v.client]}>
      <button class="vh" onclick={() => (open[v.client] = !open[v.client])} aria-expanded={!!open[v.client]}>
        <span class="vn">
          <b class="term">{v.client}</b>
          {#if vi === 0}<em class="now">当前</em>{/if}
          <small>{v.date}</small>
          <span class="chev"><Icon name="arrowDown" size={12} /></span>
        </span>
        <span class="sum">
          {#each summary(c) as s (s.label)}<span>{s.label} <b>{s.n}</b></span>{/each}
        </span>
      </button>

      {#if open[v.client]}
        <div class="vb">
          {#if c.added.length || c.removed.length}
            <h4>干员进出</h4>
            {#if c.added.length}<div class="row"><em class="tag in">进池</em>{@render ops(c.added)}</div>{/if}
            {#if c.removed.length}<div class="row"><em class="tag out">出池</em>{@render ops(c.removed, true)}</div>{/if}
          {/if}

          {#if opChanges(c).length}
            <h4>干员改动 <small>{opChanges(c).length}</small></h4>
            {#each opChanges(c) as o (o.name)}
              <div class="item">
                <button class="iname" onclick={() => showOp(o.name)}><img src={asset.operator(o.name)} alt="" loading="lazy" />{o.name}</button>
                {#if o.tier}
                  <div class="f"><i>档位</i><span class="inline"><TierBadge tier={o.tier.from} size={16} /><span class="arr">→</span><TierBadge tier={o.tier.to} size={16} /></span></div>
                {/if}
                {#if o.covenant}
                  <div class="f"><i>盟约</i><span class="inline"><span class="old">{covs(o.covenant.from)}</span><span class="arr">→</span>{covs(o.covenant.to)}</span></div>
                {/if}
                {#if o.effect}
                  <div class="f"><i>效果</i>{@render diff(o.effect.from, o.effect.to)}</div>
                {/if}
              </div>
            {/each}
          {/if}

          {#if c.covenants.length}
            <h4>盟约 <small>{c.covenants.length}</small></h4>
            {#each c.covenants as k (k.id)}
              <div class="item">
                <span class="iname"><BondIcon id={k.id} size={22} />{k.name}</span>
                {#each tierDiff(k.from, k.to) as t (t.i)}
                  <!-- 条件很长（在场6名不同的【炎】干员），单独占一行放在改动上面 -->
                  <div class="cf">
                    <i><GameText text={t.b?.condition || t.a?.condition || '基础效果'} /></i>
                    {@render diff(t.a?.text ?? '', t.b?.text ?? '')}
                  </div>
                {/each}
              </div>
            {/each}
          {/if}

          {#each CATALOGS as cat (cat.key)}
            {@const d = c[cat.key]}
            {#if diffCount(d)}
              <h4>{cat.label} <small>{diffCount(d)}</small></h4>
              {#if d.added.length}<div class="row"><em class="tag in">新增</em><span class="names">{d.added.join('、')}</span></div>{/if}
              {#if d.removed.length}<div class="row"><em class="tag out">移除</em><span class="names">{d.removed.join('、')}</span></div>{/if}
              {#each d.changed as x (x.name)}
                <div class="item">
                  <span class="iname">{#if cat.key === 'equipment'}<img class="eqi" src={asset.equipment(x.name)} alt="" loading="lazy" />{/if}{x.name}</span>
                  {#each x.fields as f (f.label)}
                    <div class="f">
                      <i>{f.label}</i>
                      {#if short(f)}
                        <span class="inline"><span class="old">{f.from || '无'}</span><span class="arr">→</span><b>{f.to || '无'}</b></span>
                      {:else}
                        {@render diff(f.from, f.to)}
                      {/if}
                    </div>
                  {/each}
                </div>
              {/each}
            {/if}
          {/each}
        </div>
      {/if}
    </section>
  {/if}
{/each}
<p class="start">{gameVersions.at(-1)!.client} · {gameVersions.at(-1)!.date} 起开始记录</p>

<style>
  .note {
    margin: 10px 2px 8px;
    font-size: var(--fs-sm);
    color: var(--fg-4);
  }
  .ver {
    margin-bottom: 6px;
    background: var(--bg-1);
    box-shadow: inset 0 0 0 1px var(--line-soft);
  }
  .ver.open {
    box-shadow:
      inset 0 0 0 1px var(--line),
      inset 0 2px 0 var(--mint);
  }
  .vh {
    display: flex;
    flex-direction: column;
    gap: 5px;
    width: 100%;
    padding: 9px 10px 8px;
    text-align: left;
  }
  .vh:hover {
    background: var(--bg-2);
  }
  .vn {
    display: flex;
    align-items: center;
    gap: 7px;
  }
  .vn b {
    font-size: var(--fs-xl);
    color: var(--fg-1);
  }
  .open .vn b {
    color: var(--mint);
  }
  .now {
    font-style: normal;
    font-size: var(--fs-2xs);
    font-weight: var(--fw-bold);
    padding: 1px 5px;
    color: var(--mint-ink);
    background: var(--mint);
  }
  .vn small {
    font-size: var(--fs-sm);
    color: var(--fg-4);
    font-variant-numeric: tabular-nums;
  }
  .chev {
    display: inline-flex;
    margin-left: auto;
    color: var(--fg-4);
    transition: transform var(--t-fast);
  }
  .open .chev {
    transform: rotate(180deg);
  }
  .sum {
    display: flex;
    flex-wrap: wrap;
    gap: 4px;
  }
  .sum span {
    font-size: var(--fs-xs);
    padding: 1px 6px;
    color: var(--fg-3);
    background: var(--bg-2);
  }
  .sum b {
    color: var(--fg-1);
    font-variant-numeric: tabular-nums;
  }
  .vb {
    padding: 0 10px 10px;
    border-top: 1px solid var(--line-soft);
  }
  h4 {
    display: flex;
    align-items: baseline;
    gap: 6px;
    margin: 12px 0 6px;
    font-size: var(--fs-sm);
    font-weight: var(--fw-bold);
    color: var(--fg-2);
  }
  h4 small {
    font-weight: var(--fw-base);
    color: var(--fg-4);
  }
  .row {
    display: flex;
    align-items: flex-start;
    gap: 8px;
    margin-bottom: 6px;
  }
  .tag {
    flex: none;
    margin-top: 2px;
    font-style: normal;
    font-size: var(--fs-2xs);
    font-weight: var(--fw-bold);
    padding: 1px 5px;
  }
  .tag.in {
    color: var(--mint-ink);
    background: var(--mint);
  }
  .tag.out {
    color: var(--fg-3);
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .names {
    font-size: var(--fs-base);
    color: var(--fg-2);
    line-height: 1.5;
  }
  .ops {
    display: flex;
    flex-wrap: wrap;
    gap: 6px;
  }
  .op {
    display: flex;
    flex-direction: column;
    align-items: center;
    gap: 2px;
    width: 52px;
  }
  .op img {
    width: 44px;
    height: 44px;
    object-fit: cover;
    background: var(--bg-2);
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .op span {
    font-size: var(--fs-xs);
    color: var(--fg-2);
    white-space: nowrap;
  }
  .op:hover span {
    color: var(--fg-1);
  }
  .op.gone img {
    filter: grayscale(1);
    opacity: 0.55;
  }
  .op.gone span {
    color: var(--fg-4);
    text-decoration: line-through;
  }
  .item {
    padding: 7px 0;
    border-top: 1px solid var(--line-soft);
  }
  h4 + .item {
    border-top: 0;
    padding-top: 0;
  }
  .iname {
    display: inline-flex;
    align-items: center;
    gap: 6px;
    margin-bottom: 4px;
    font-size: var(--fs-md);
    font-weight: var(--fw-semi);
    color: var(--fg-1);
  }
  .iname img {
    width: 24px;
    height: 24px;
    object-fit: cover;
  }
  .iname img.eqi {
    object-fit: contain;
  }
  button.iname:hover {
    color: var(--mint);
  }
  .f {
    display: grid;
    grid-template-columns: 4.5em 1fr;
    gap: 6px;
    padding: 2px 0;
    font-size: var(--fs-base);
    line-height: 1.5;
  }
  .f > i {
    font-style: normal;
    font-size: var(--fs-sm);
    color: var(--fg-4);
    padding-top: 1px;
    overflow-wrap: anywhere;
  }
  .cf {
    display: grid;
    gap: 2px;
    padding: 3px 0 3px 8px;
    font-size: var(--fs-base);
    line-height: 1.5;
    box-shadow: inset 2px 0 0 var(--line);
  }
  .cf + .cf {
    margin-top: 4px;
  }
  .cf > i {
    font-style: normal;
    font-size: var(--fs-sm);
    color: var(--fg-3);
  }
  .inline {
    display: inline-flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 5px;
    color: var(--fg-1);
  }
  .inline b {
    font-weight: var(--fw-semi);
    color: var(--mint);
  }
  .old {
    color: var(--fg-4);
  }
  .arr {
    color: var(--fg-4);
  }
  .diff {
    display: grid;
    gap: 2px;
    min-width: 0;
  }
  .diff s {
    text-decoration: none;
    color: var(--fg-4);
    font-size: var(--fs-sm);
  }
  /* 旧文字整体压暗，不再给标签上色，免得和新文字抢 */
  .diff s :global(b) {
    color: inherit;
  }
  .diff span {
    color: var(--fg-1);
  }
  .start {
    margin: 10px 0 0;
    text-align: center;
    font-size: var(--fs-xs);
    color: var(--fg-4);
  }
</style>
