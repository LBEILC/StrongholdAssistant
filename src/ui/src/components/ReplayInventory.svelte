<script lang="ts">
  import type { ReplayTable } from '../lib/api'
  import { asset } from '../lib/assets'
  import { replaySlots, shopMark } from '../lib/replay'
  import { app } from '../lib/state.svelte'
  import ReplayTile, { replayName } from './ReplayTile.svelte'
  import Icon from './Icon.svelte'

  let { table }: { table: ReplayTable } = $props()
  const bench = $derived(table.bench)
  const shop = $derived(table.shop)
  const overflow = $derived([...(bench?.units ?? []), ...(bench?.items ?? [])].filter(p => p.col === null))
  const wearing = $derived([...(table.board ?? []), ...(bench?.units ?? [])].filter(u => u.equipment.length))
  const labels = { key: '关键', tracked: '追踪', pickable: '可抓' }
  const styles = $derived(app.settings.markerStyles)
  const buy = $derived(app.liveReady && app.shopAdvice?.action?.kind === 'buy' ? app.shopAdvice.action.shopSlot : null)
  const marks = $derived.by(() => {
    const result = new Map<number, keyof typeof labels>()
    if (!app.liveReady || !app.settings.shopMarkers || !shop || shop.state === 'closed') return result
    for (const offer of shop.offers) {
      const name = replayName(offer)
      if (!name) continue
      const hostMarks = app.match.liveShopMarks
      let kind = shopMark(hostMarks, offer.slot)
      // 旧宿主未给分组结果时，只标记追踪列表里能确定身份的商品。
      if (!hostMarks && (offer.kind === 'char' ? app.tracked : app.trackedEq).has(name)) {
        const key = offer.kind === 'char' ? app.active?.members.some(m => m.name === name && m.key) : app.priorityEq.has(name)
        kind = key ? 'key' : 'tracked'
      }
      if (kind && styles[kind].show) result.set(offer.slot, kind)
    }
    return result
  })
</script>

{#if overflow.length}
  <div class="row extra">
    <span>整备区溢出 · 位置未知</span>
    {#each overflow as piece}
      <span class="group"><ReplayTile {piece} />{replayName(piece) || ('charId' in piece ? '未知干员' : '未知装备')}</span>
    {/each}
  </div>
{/if}
{#if wearing.length}
  <div class="row worn">
    <span>已穿戴</span>
    {#each wearing as u}
      {@const pos = u.zone === 'board' ? `棋盘 ${u.col + 1} 列 ${u.row + 1} 行` : u.col === null ? '整备区位置未知' : `整备区第 ${u.col} 格`}
      <span class="group">
        <ReplayTile piece={u} label={pos} compact />
        <Icon name="arrowRight" size={12} />
        {#each u.equipment as piece}
          <ReplayTile {piece} label={`${pos} · ${replayName(u) || '未知干员'}`} compact />
        {/each}
      </span>
    {/each}
  </div>
{/if}
{#if bench}
  <div class="row items">
    <span>备用装备</span>
    {#each { length: 7 } as _, i}
      {@const piece = bench.items.find(item => item.col === i)}
      <span class="item-slot" data-col={i}>
        {#if piece}<ReplayTile {piece} label={`装备第 ${i + 1} 格`} compact />{/if}
      </span>
    {/each}
  </div>
{/if}

<div class="stock" style:--coin="url({asset.hud('s_icon_gold')})">
  {#if !shop || shop.state === 'closed'}
    <div class="row"><strong>商店</strong>{shop ? '已关闭' : '暂无数据'}</div>
  {:else}
    {@const slots = replaySlots(shop)}
    <div class="row funds">
      <strong>{shop.state === 'choice' ? '免费三选一' : '商店'}</strong>
      <span class="money" title="当前资金"><i></i>资金 {shop.money}</span>
      <span>终端 {shop.level} 级</span>
      {#if shop.upgradeCost !== null}<span>升级 {shop.upgradeCost}</span>{:else if shop.level === 6}<span>已满级</span>{/if}
    </div>
    <div class="offers" style:grid-template-columns="repeat({slots.length}, minmax(0, 1fr))">
      {#each slots as offer, i}
        {@const mark = marks.get(i)}
        {@const suggested = buy === i}
        <div class="offer" class:locked={offer?.locked} class:marked={mark} class:secondary={mark === 'pickable'}
          class:suggested data-slot={i} style:--mark={mark ? styles[mark].color : undefined}>
          {#if offer}
            {@const name = replayName(offer) || (offer.kind === 'char' ? '未知干员' : '未知装备')}
            <ReplayTile piece={offer} label={app.liveReady ? [mark && labels[mark], suggested && '建议购买'].filter(Boolean).join(' · ') : `第 ${i + 1} 格`} />
            <span class="name" title={name}>{name}</span>
            <span class="money">
              {#if offer.locked}<span class="lock" title="已冻结" role="img" aria-label="已冻结"><Icon name="lockFill" size={12} /></span>{/if}
              {#if offer.price === 0}免费{:else}<i></i>{offer.price}{/if}
            </span>
            {#if buy !== null || (marks.size && styles.labels)}
              <span class="flag">
                {#if mark && styles.labels}<b>{labels[mark]}</b>{/if}
                {#if suggested}<b class="buy">建议</b>{/if}
              </span>
            {/if}
          {:else}
            <span class="vacant">空槽</span>
          {/if}
        </div>
      {/each}
    </div>
  {/if}
</div>

<style>
  .row, .group, .money, .lock {
    display: flex;
    align-items: center;
    gap: 4px;
  }
  .row {
    flex-wrap: wrap;
    gap: 6px;
    font-size: var(--fs-sm);
    color: var(--fg-2);
  }
  .row > span:first-child { flex: none; }
  .extra { color: var(--gold); }
  .group { background: var(--bg-2); padding: 2px 4px; gap: 2px; --piece: 24px; }
  .items { display: grid; grid-template-columns: auto repeat(7, minmax(0, 1fr)); gap: 3px; }
  .item-slot {
    display: grid;
    place-items: center;
    height: 30px;
    --piece: min(100%, 28px);
    background: var(--bg-2);
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .stock { border-top: 1px solid var(--line); padding-top: 7px; }
  strong { color: var(--fg-1); }
  .funds { column-gap: 10px; }
  .money { color: var(--gold); font-weight: 600; gap: 2px; }
  .money i { width: 13px; height: 13px; background: currentColor; mask: var(--coin) center / contain no-repeat; }
  .offers { display: grid; gap: 3px; margin-top: 6px; }
  .offer {
    display: flex;
    flex-direction: column;
    align-items: center;
    justify-content: center;
    gap: 3px;
    padding: 4px 1px;
    --piece: min(94%, 42px);
    background: var(--bg-2);
    font-size: var(--fs-xs);
    min-height: 76px;
  }
  .name { max-width: 100%; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .vacant { color: var(--fg-3); }
  .locked { background: var(--mint-tint); box-shadow: inset 0 0 0 1px var(--mint); }
  .lock { color: var(--mint); }
  .marked, .suggested {
    outline: 2px solid var(--mark, var(--mint));
    outline-offset: -2px;
  }
  .offer:has(.flag) { justify-content: flex-start; }
  .secondary { outline: 1px dashed var(--mark); outline-offset: -1px; }
  .flag {
    min-height: 1.4em;
    display: flex;
    flex-wrap: wrap;
    justify-content: center;
    gap: 2px;
  }
  .flag b {
    padding: 0 3px;
    font-size: var(--fs-2xs);
    line-height: 1.4;
    background: #10151a;
    color: color-mix(in srgb, var(--mark) 65%, white);
  }
  .flag b.buy { color: var(--mint-ink); background: var(--mint); }
</style>
