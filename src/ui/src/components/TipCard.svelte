<script lang="ts">
  import { app } from '../lib/state.svelte'
  import { api } from '../lib/api'
  import { ago, plaza } from '../lib/plaza.svelte'
  import { openMenu, type MenuEntry } from '../lib/menu.svelte'
  import { tips, KIND_LABEL, TIP_STALE_AT, changedSince, isOld, isStale, openTarget, sameTarget, targetExists, targetImage, targetName, type TipView } from '../lib/tips.svelte'
  import type { TipTarget } from '../lib/api'
  import BondIcon from './BondIcon.svelte'
  import Icon from './Icon.svelte'

  // 一条 Tip（436）。compact：图鉴详情、本局首领卡里用，字小一号；here：所在详情的对象，不再重复显示这个对象
  let { view, compact = false, here = null, lit = false }: { view: TipView; compact?: boolean; here?: TipTarget | null; lit?: boolean } = $props()
  const r = $derived(view.remote)
  /** 自己写的：本地的，或者网站上写的 */
  const mine = $derived(!!view.local || !!r?.mine)
  const stale = $derived(isStale(view))
  const old = $derived(isOld(view.gameVersion))
  const changed = $derived(old ? changedSince(view.gameVersion, view.targets) : [])
  const shown = $derived(here ? view.targets.filter((t) => !sameTarget(t, here!)) : view.targets)
  let busy = $state(false)

  async function run(f: () => Promise<unknown>) {
    busy = true
    try {
      await f()
    } catch (e) {
      app.showToast((e as Error).message, true)
    } finally {
      busy = false
    }
  }

  function more(e: MouseEvent) {
    const items: MenuEntry[] = []
    if (mine) {
      items.push({ label: '编辑', icon: 'pencil', run: () => tips.edit(view) })
      if (old || (r?.outdated ?? 0) > 0 || stale)
        items.push({ label: '按当前版本确认（仍然有效）', icon: 'check', run: () => run(async () => (await tips.confirm(view), app.showToast('已按当前版本确认'))) })
      const fixed = !!(view.local?.fixed ?? r?.fixed)
      items.push({ label: fixed ? '取消「已修复」' : '标为已修复 / 已过时', icon: 'history', run: () => run(() => tips.setFixed(view, !fixed)) })
      if (view.local && !view.local.sharedId) items.push({ label: '共享到广场', icon: 'share', run: () => tips.edit(view, true) })
      if (view.local?.sharedId) items.push({ label: '取消共享（只留在本机）', icon: 'lock', confirm: '再点一次取消共享', run: () => run(async () => (await tips.unshare(view), app.showToast('已取消共享，只留在本机'))) })
      items.push('sep')
      items.push({ label: view.local?.sharedId ? '删除（广场上的一起删）' : '删除', icon: 'trash', tone: 'danger', confirm: '再点一次删除', run: () => run(async () => (await tips.remove(view), app.showToast('已删除'))) })
    } else {
      items.push({ label: '复制文字', icon: 'copy', run: () => (api.copyText(view.text), app.showToast('已复制')) })
      items.push({ label: '举报', icon: 'flag', run: () => (tips.reporting = r) })
    }
    openMenu(e, { title: KIND_LABEL[view.kind], sub: r ? r.author.nickname : '我的错题本', items })
  }
</script>

{#snippet chip(t: TipTarget)}
  {@const img = targetImage(t)}
  {@const ok = targetExists(t)}
  <button class="tg" class:gone={!ok} disabled={!ok || t.kind === 'strategy'} onclick={() => openTarget(t)} title={ok ? (t.kind === 'strategy' ? targetName(t) : `看 ${targetName(t)} 的详情`) : '已不在当前版本'}>
    {#if t.kind === 'covenant' && ok}<BondIcon id={t.id} size={16} />{:else if img && ok}<img src={img} alt="" loading="lazy" />{/if}
    <span>{targetName(t)}</span>
  </button>
{/snippet}

<article class="tip k-{view.kind}" class:compact class:stale class:lit oncontextmenu={more}>
  <header>
    <span class="kd">{KIND_LABEL[view.kind]}</span>
    {#if r}
      <span class="by">{r.mine ? '我' : r.author.nickname}</span>
    {/if}
    {#if view.local}
      <span class="own" title={view.local.sharedId ? '在我的错题本里，也共享到了广场' : '只在我的错题本里，别人看不到'}>
        <Icon name={view.local.sharedId ? 'share' : 'lock'} size={11} />{view.local.sharedId ? '已共享' : '仅自己'}
      </span>
    {/if}
    <span class="t">{ago(r?.createdAt ?? view.local!.createdAt)}</span>
    <span class="sp"></span>
    {#if stale}
      <span class="st" title={(view.local?.fixed ?? r?.fixed) ? '作者标了已修复 / 已过时' : `${r?.outdated} 人反馈已过时`}>可能已过时</span>
    {/if}
    {#if old}<span class="ver" title="按 {view.gameVersion} 写的；之后的版本可能已经变了">旧版 {view.gameVersion}</span>{/if}
    {#if mine}<button class="mo" onclick={() => tips.edit(view)} aria-label="编辑" title="编辑"><Icon name="pencil" size={13} /></button>{/if}
    <button class="mo" onclick={more} aria-label="更多"><Icon name="more" size={14} /></button>
  </header>
  <p class="tx">{view.text}</p>
  {#if shown.length}
    <div class="tgs">
      {#each shown as t (t.kind + t.id)}{@render chip(t)}{/each}
    </div>
  {/if}
  {#if changed.length}
    <p class="chg"><Icon name="warn" size={12} />{changed.join('、')} 在 {view.gameVersion} 之后改过，先核对再用。</p>
  {/if}
  {#if r}
  <footer>
      <button class="act" class:on={r.liked} disabled={busy || plaza.loggingIn} onclick={() => run(() => tips.like(r!))} title={r.liked ? '取消「有用」' : '这条有用'}>
        <Icon name={r.liked ? 'thumbFill' : 'thumb'} size={13} />有用{#if r.likes}<b>{r.likes}</b>{/if}
      </button>
      {#if !r.mine && !view.local}
        <button class="act" class:on={r.favorited} disabled={busy || plaza.loggingIn} onclick={() => run(() => tips.favorite(r!))} title={r.favorited ? '从我的错题本移除' : '收藏到我的错题本'}>
          <Icon name={r.favorited ? 'starFill' : 'star'} size={13} />{r.favorited ? '已收藏' : '收藏'}
        </button>
        <button class="act warnish" class:on={r.outdatedMine} disabled={busy || plaza.loggingIn} onclick={() => run(() => tips.outdated(r!))} title={r.outdatedMine ? '撤回反馈' : `觉得这条已经不对了（满 ${TIP_STALE_AT} 人会排到后面）`}>
          <Icon name="history" size={13} />{r.outdatedMine ? '已反馈过时' : '已过时'}{#if r.outdated}<b>{r.outdated}</b>{/if}
        </button>
      {:else}
        {#if r.favorites}<span class="cnt"><Icon name="star" size={12} />{r.favorites} 人收藏</span>{/if}
        {#if r.outdated}<span class="cnt warnish"><Icon name="history" size={12} />{r.outdated} 人反馈过时</span>{/if}
      {/if}
  </footer>
  {/if}
</article>

<style>
  .tip {
    --kc: var(--red-fg);
    --kc-rgb: var(--red-fg-rgb);
    display: grid;
    gap: 6px;
    padding: 8px 10px;
    background: rgb(var(--shade-rgb) / 0.22);
    box-shadow: inset 0 0 0 1px var(--line-soft);
  }
  .k-trick {
    --kc: var(--mint);
    --kc-rgb: var(--mint-rgb);
  }
  .lit {
    background: linear-gradient(180deg, rgb(var(--mint-rgb) / 0.1), transparent 80%), rgb(var(--shade-rgb) / 0.22);
    box-shadow: inset 0 0 0 1px var(--mint-lo);
  }
  .stale {
    opacity: 0.62;
  }
  .stale:hover {
    opacity: 1;
  }
  header,
  footer {
    display: flex;
    align-items: center;
    gap: 6px;
    min-width: 0;
    font-size: var(--fs-sm);
    color: var(--fg-4);
  }
  .kd {
    flex: none;
    padding: 0 5px;
    font-size: var(--fs-xs);
    font-weight: var(--fw-bold);
    line-height: 16px;
    color: var(--kc);
    background: rgb(var(--kc-rgb) / 0.14);
    box-shadow: inset 0 0 0 1px rgb(var(--kc-rgb) / 0.5);
  }
  .by {
    min-width: 0;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
    color: var(--fg-2);
  }
  .own {
    flex: none;
    display: inline-flex;
    align-items: center;
    gap: 2px;
    color: var(--fg-3);
  }
  .t {
    flex: none;
  }
  .sp {
    flex: 1;
  }
  .ver,
  .st {
    flex: none;
    padding: 0 4px;
    font-size: var(--fs-xs);
    line-height: 16px;
    white-space: nowrap;
  }
  .ver {
    color: var(--gold);
    box-shadow: inset 0 0 0 1px rgb(var(--gold-rgb) / 0.6);
  }
  .st {
    color: var(--fg-3);
    box-shadow: inset 0 0 0 1px var(--line-strong);
  }
  .mo {
    flex: none;
    width: 22px;
    height: 20px;
    margin: -2px -4px -2px 0;
    display: grid;
    place-items: center;
    color: var(--fg-4);
  }
  .mo:hover {
    color: var(--fg-1);
    background: var(--bg-4);
  }
  .tx {
    margin: 0;
    font-size: var(--fs-base);
    line-height: 1.6;
    color: var(--fg-1);
    white-space: pre-wrap;
    word-break: break-word;
    user-select: text;
  }
  .compact .tx {
    font-size: var(--fs-sm);
    line-height: 1.55;
  }
  .tgs {
    display: flex;
    flex-wrap: wrap;
    gap: 4px;
  }
  .tg {
    display: inline-flex;
    align-items: center;
    gap: 4px;
    height: 20px;
    padding: 0 6px 0 2px;
    font-size: var(--fs-sm);
    color: var(--fg-2);
    background: var(--bg-3);
  }
  .tg:not(:has(img, :global(.bond))) {
    padding-left: 6px;
  }
  .tg img {
    width: 16px;
    height: 16px;
    object-fit: cover;
  }
  .tg:hover:not(:disabled) {
    color: var(--fg-0);
    background: var(--bg-4);
  }
  .tg:disabled {
    cursor: default;
  }
  .tg.gone {
    color: var(--fg-4);
    text-decoration: line-through;
  }
  .chg {
    margin: 0;
    display: flex;
    gap: 4px;
    align-items: flex-start;
    font-size: var(--fs-sm);
    line-height: 1.5;
    color: var(--gold);
  }
  .chg :global(svg) {
    flex: none;
    margin-top: 2px;
  }
  .act {
    display: inline-flex;
    align-items: center;
    gap: 3px;
    height: 22px;
    padding: 0 6px;
    margin-left: -6px;
    font-size: var(--fs-sm);
    color: var(--fg-3);
  }
  .act + .act {
    margin-left: 0;
  }
  .act b {
    margin-left: 2px;
    font-weight: var(--fw-bold);
  }
  .act:hover:not(:disabled) {
    color: var(--fg-1);
    background: var(--bg-4);
  }
  .act.on {
    color: var(--mint);
  }
  .act.warnish.on {
    color: var(--gold);
  }
  .cnt {
    display: inline-flex;
    align-items: center;
    gap: 3px;
  }
  .cnt.warnish {
    color: var(--gold);
  }
</style>
