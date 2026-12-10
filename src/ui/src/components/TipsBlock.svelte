<script lang="ts">
  import { app } from '../lib/state.svelte'
  import { tips, targetKey, type Tip } from '../lib/tips.svelte'
  import type { TipTarget } from '../lib/api'
  import TipCard from './TipCard.svelte'
  import Icon from './Icon.svelte'

  // 图鉴详情里的「Tips」（436）：我的错题本里挂了它的在前，再接广场上最有用的 3 条。
  // 打开详情时才去广场取（2 分钟内重开不重复取）；连不上就只显示本地的，加一行小字
  let { target }: { target: TipTarget } = $props()
  let remote = $state<Tip[]>([])
  let loading = $state(true)
  let offline = $state(false)
  $effect(() => {
    const key = targetKey(target)
    loading = true
    offline = false
    remote = []
    tips
      .list({ target, limit: 4 })
      .then((r) => key === targetKey(target) && (remote = r.tips))
      .catch(() => key === targetKey(target) && (offline = true))
      .finally(() => key === targetKey(target) && (loading = false))
  })
  const local = $derived(tips.localFor(target))
  // 自己共享过的那条不占广场的 3 个名额
  const views = $derived.by(() => {
    const shared = new Set(local.flatMap((l) => (l.sharedId ? [l.sharedId] : [])))
    return tips.merge(local, [...remote.filter((r) => shared.has(r.id)), ...remote.filter((r) => !shared.has(r.id)).slice(0, 3)])
  })
  function all() {
    tips.focus = { target }
    app.detail = null
    app.tab = 'codex'
  }
</script>

<section class="tb">
  <div class="hd">
    <b><Icon name="bulb" size={14} />Tips</b>
    <span class="sub">踩坑和技巧</span>
    <span class="sp"></span>
    <button class="lnk" onclick={all}>全部<Icon name="arrowRight" size={12} /></button>
    <button class="lnk wr" onclick={() => tips.write(target)}><Icon name="pencil" size={12} />写一条</button>
  </div>
  {#if views.length}
    <div class="list">
      {#each views as v (v.key)}<TipCard view={v} compact here={target} />{/each}
    </div>
  {:else if !loading}
    <p class="empty">{offline ? '' : '还没有人写过。'}踩过坑、发现了窍门，可以记一条，默认只存在本机。</p>
  {/if}
  {#if loading && !views.length}<p class="empty">正在取广场上的 Tips…</p>{/if}
  {#if offline}<p class="off">无法连接阵容广场，仅显示我的错题本。</p>{/if}
</section>

<style>
  .tb {
    display: grid;
    gap: 6px;
    margin-top: 12px;
  }
  .hd {
    display: flex;
    align-items: center;
    gap: 8px;
  }
  .hd b {
    display: inline-flex;
    align-items: center;
    gap: 4px;
    font-size: var(--fs-md);
    color: var(--fg-1);
  }
  .hd b :global(svg) {
    color: var(--gold);
  }
  .sub {
    font-size: var(--fs-sm);
    color: var(--fg-4);
  }
  .sp {
    flex: 1;
  }
  .lnk {
    display: inline-flex;
    align-items: center;
    gap: 2px;
    height: 22px;
    padding: 0 4px;
    font-size: var(--fs-sm);
    color: var(--fg-3);
  }
  .lnk:hover {
    color: var(--fg-1);
    background: var(--bg-4);
  }
  .wr {
    gap: 3px;
    color: var(--mint);
  }
  .list {
    display: grid;
    gap: 4px;
  }
  .empty,
  .off {
    margin: 0;
    font-size: var(--fs-sm);
    line-height: 1.5;
    color: var(--fg-4);
  }
  .off {
    color: var(--gold);
  }
</style>
