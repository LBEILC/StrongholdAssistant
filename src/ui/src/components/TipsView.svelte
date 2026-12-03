<script module lang="ts">
  import type { TipKind, TipTarget } from '../lib/api'
  // 全部 / 错题本、筛的对象、类型、排序、搜索放在模块里：切走顶栏标签页再回来还在（SA-31）
  let view = $state<'all' | 'mine'>('all')
  let target = $state<TipTarget | null>(null)
  let tipId = $state<string | null>(null)
  let kind = $state<TipKind | null>(null)
  let sort = $state<'useful' | 'new'>('useful')
  let q = $state('')
  let qd = $state('')
</script>

<script lang="ts">
  import { plaza } from '../lib/plaza.svelte'
  import { tips, KIND_LABEL, TARGET_LABEL, targetName, type Tip, type TipView } from '../lib/tips.svelte'
  import TipCard from './TipCard.svelte'
  import Icon from './Icon.svelte'

  // 图鉴「Tips」子页（436）：全部（广场）/ 我的错题本（本机写的 + 收藏的）。
  // 从详情「全部」点进来时筛那个对象；从站内消息点进来时把那条顶在最前面
  $effect(() => {
    const f = tips.focus
    if (!f) return
    tips.focus = null
    view = f.mineView ? 'mine' : 'all'
    target = f.target
    tipId = f.tipId ?? null
    kind = null
    q = qd = ''
  })
  // 搜索停手 300 毫秒再查
  $effect(() => {
    const v = q
    const t = setTimeout(() => (qd = v), 300)
    return () => clearTimeout(t)
  })

  // 全部：广场列表
  let remote = $state<Tip[]>([])
  let cursor = $state<string | null>(null)
  let loading = $state(false)
  let err = $state('')
  let retry = $state(0)
  const query = $derived({ target, kind, q: qd, sort })
  async function load(more = false) {
    const at = query
    loading = true
    err = ''
    try {
      const r = await tips.list({ ...at, cursor: more ? cursor : null })
      if (at !== query) return
      remote = more ? [...remote, ...r.tips] : r.tips
      cursor = r.cursor
    } catch (e) {
      if (at === query) err = (e as Error).message
    } finally {
      if (at === query) loading = false
    }
  }
  $effect(() => {
    void retry
    if (view === 'all') void query, load()
  })

  // 从消息点进来的那一条
  let pinned = $state<Tip | null>(null)
  $effect(() => {
    const id = tipId
    pinned = null
    if (id) plaza.call<Tip>('GET', `/tips/${id}`).then((t) => id === tipId && (pinned = t), () => {})
  })

  // 我的错题本：本机的筛选在这里做；收藏的要登录
  let favs = $state<Tip[]>([])
  let favErr = $state('')
  $effect(() => {
    if (view !== 'mine' || !plaza.token) return
    void retry
    favErr = ''
    tips.list({ favorite: true, limit: 50 }).then((r) => (favs = r.tips), (e) => (favErr = (e as Error).message))
  })
  const hit = (t: { kind: TipKind; text: string; targets: TipTarget[] }) =>
    (!kind || t.kind === kind) && (!target || t.targets.some((x) => x.kind === target!.kind && x.id === target!.id)) && (!qd.trim() || (t.text + t.targets.map(targetName).join(' ')).includes(qd.trim()))
  const mineViews = $derived(tips.merge(tips.mine.filter(hit), []))
  const favViews = $derived(tips.views(favs.filter(hit)).filter((v) => !v.local && v.remote!.favorited))
  const allViews = $derived<TipView[]>(tips.views(remote.filter((r) => r.id !== pinned?.id)))

  const KINDS: (TipKind | null)[] = [null, 'pitfall', 'trick']
</script>

<div class="tv">
  <div class="bar">
    <div class="sw" role="tablist">
      <button role="tab" class:on={view === 'all'} aria-selected={view === 'all'} onclick={() => (view = 'all')}>全部</button>
      <button role="tab" class:on={view === 'mine'} aria-selected={view === 'mine'} onclick={() => (view = 'mine')}><Icon name="book" size={13} />我的错题本{#if tips.mine.length}<em>{tips.mine.length}</em>{/if}</button>
    </div>
    <span class="sp"></span>
    <button class="write" onclick={() => tips.write(target)}><Icon name="pencil" size={13} />写一条</button>
  </div>
  <div class="search">
    <span class="si"><Icon name="search" size={15} /></span>
    <input bind:value={q} placeholder="搜 Tips 内容、作者、干员装备" />
  </div>
  <div class="flt">
    {#each KINDS as k (k)}
      <button class="chip" class:on={kind === k} onclick={() => (kind = k)}>{k ? KIND_LABEL[k] : '全部类别'}</button>
    {/each}
    {#if target}
      <button class="chip on tgt" onclick={() => (target = null)} title="不再只看它">{TARGET_LABEL[target.kind]} · {targetName(target)}<Icon name="close" size={11} /></button>
    {/if}
    <span class="sp"></span>
    {#if view === 'all'}
      <button class="srt" class:on={sort === 'useful'} onclick={() => (sort = 'useful')}>最有用</button>
      <button class="srt" class:on={sort === 'new'} onclick={() => (sort = 'new')}>最新</button>
    {/if}
  </div>

  {#if view === 'all'}
    {#if pinned}<TipCard view={tips.views([pinned])[0]} lit />{/if}
    {#if err}
      <p class="note bad">{err}<button class="lnk" onclick={() => retry++}>重试</button></p>
    {:else if !loading && !allViews.length}
      <p class="note">{qd || kind || target ? '没有符合条件的 Tips。' : '广场上还没有 Tips。'}踩过的坑、发现的窍门都可以写一条。</p>
    {/if}
    <div class="list">
      {#each allViews as v (v.key)}<TipCard view={v} here={target} />{/each}
    </div>
    {#if loading}<p class="note">加载中…</p>{:else if cursor}<button class="lnk more" onclick={() => load(true)}>更多</button>{/if}
    <p class="foot">「已过时」满 3 人或作者标了已修复的排到后面、变暗；按旧版本写的标「旧版」，不隐藏。</p>
  {:else}
    <h4>我写的<em>{mineViews.length}</em></h4>
    {#if mineViews.length}
      <div class="list">
        {#each mineViews as v (v.key)}<TipCard view={v} here={target} />{/each}
      </div>
    {:else}
      <p class="note">{tips.mine.length ? '没有符合条件的。' : '还没写过。默认只存在这台电脑，写的时候勾「共享到广场」别人才看得到。'}</p>
    {/if}
    <h4>收藏的<em>{plaza.token ? favViews.length : ''}</em></h4>
    {#if !plaza.token}
      <p class="note">登录阵容广场后，收藏别人的 Tip 会出现在这里。<button class="lnk" disabled={plaza.loggingIn} onclick={() => plaza.login()}>{plaza.loggingIn ? '等待登录…' : '登录'}</button></p>
    {:else if favErr}
      <p class="note bad">{favErr}<button class="lnk" onclick={() => retry++}>重试</button></p>
    {:else if favViews.length}
      <div class="list">
        {#each favViews as v (v.key)}<TipCard view={v} here={target} />{/each}
      </div>
    {:else}
      <p class="note">还没收藏过。看到有用的点「收藏」就会放进这里。</p>
    {/if}
  {/if}
</div>

<style>
  .tv {
    display: grid;
    gap: 8px;
    padding-bottom: 16px;
  }
  .bar,
  .flt {
    display: flex;
    align-items: center;
    gap: 6px;
  }
  .flt {
    flex-wrap: wrap;
    gap: 4px;
  }
  .sp {
    flex: 1;
  }
  .sw {
    display: flex;
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .sw button {
    display: inline-flex;
    align-items: center;
    gap: 4px;
    height: 26px;
    padding: 0 10px;
    font-size: var(--fs-base);
    color: var(--fg-3);
  }
  .sw button em {
    font-style: normal;
    font-size: var(--fs-xs);
    color: var(--fg-4);
  }
  .sw button.on {
    color: var(--fg-0);
    background: var(--bg-4);
    box-shadow: inset 0 -2px 0 var(--mint);
  }
  .write {
    display: inline-flex;
    align-items: center;
    gap: 4px;
    height: 26px;
    padding: 0 10px;
    font-size: var(--fs-base);
    font-weight: var(--fw-bold);
    color: var(--mint-ink);
    background: var(--mint);
  }
  .write:hover {
    background: var(--mint-hi);
  }
  .search {
    position: relative;
    display: flex;
  }
  .si {
    position: absolute;
    left: 8px;
    top: 7px;
    color: var(--fg-4);
  }
  .search input {
    flex: 1;
    height: 30px;
    padding: 0 8px 0 30px;
    font: inherit;
    font-size: var(--fs-base);
    color: var(--fg-1);
    background: var(--bg-1);
    border: 0;
    outline: 0;
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .search input:focus {
    box-shadow: inset 0 0 0 1px var(--mint-lo);
  }
  .chip,
  .srt {
    display: inline-flex;
    align-items: center;
    gap: 3px;
    height: 22px;
    padding: 0 8px;
    font-size: var(--fs-sm);
    color: var(--fg-3);
    background: var(--bg-2);
  }
  .chip.on {
    color: var(--mint);
    background: rgb(var(--mint-rgb) / 0.12);
    box-shadow: inset 0 0 0 1px var(--mint-lo);
  }
  .srt {
    background: none;
    padding: 0 4px;
  }
  .srt.on {
    color: var(--fg-0);
    font-weight: var(--fw-bold);
  }
  .chip:hover,
  .srt:hover {
    color: var(--fg-1);
  }
  .list {
    display: grid;
    gap: 4px;
  }
  h4 {
    display: flex;
    align-items: baseline;
    gap: 6px;
    margin: 6px 0 0;
    font-size: var(--fs-md);
    color: var(--fg-1);
  }
  h4 em {
    font-style: normal;
    font-size: var(--fs-sm);
    color: var(--fg-4);
  }
  .note,
  .foot {
    margin: 0;
    font-size: var(--fs-sm);
    line-height: 1.6;
    color: var(--fg-4);
  }
  .note.bad {
    color: var(--red-fg);
  }
  .foot {
    margin-top: 4px;
  }
  .lnk {
    margin-left: 6px;
    font-size: var(--fs-sm);
    color: var(--mint);
  }
  .lnk:hover {
    text-decoration: underline;
  }
  .more {
    justify-self: center;
    margin: 0;
    padding: 4px 12px;
  }
</style>
