<script lang="ts">
  import { untrack } from 'svelte'
  import { api, type Tip, type TipKind, type TipTarget } from '../api'
  import { link, router } from '../router.svelte'
  import { session, toast } from '../session.svelte'
  import { KIND_LABEL, TARGET_LABEL, allTargets, parseTarget, targetImage, targetName, targetParam } from '../tips'
  import { demoTips } from '../demo-tips'
  import Icon from '../components/Icon.svelte'
  import TipCard from '../components/TipCard.svelte'
  import TipEditor from '../components/TipEditor.svelte'
  import ReportDialog from '../components/ReportDialog.svelte'

  // Tips（436）：卫戍协议的踩坑和技巧。全部 / 我写的 / 收藏的；按类别、挂载对象筛，搜索。本地开发加 ?demo 用示例数据
  let { target: targetParamValue, tip: tipId, view }: { target: string | null; tip: string | null; view: 'all' | 'mine' | 'fav' } = $props()
  const demo = import.meta.env.DEV && new URLSearchParams(location.search).has('demo')
  const target = $derived(parseTarget(targetParamValue))

  let kind = $state<TipKind | null>(null)
  let sort = $state<'useful' | 'new'>('useful')
  let q = $state('')
  let qd = $state('')
  $effect(() => {
    const v = q
    const t = setTimeout(() => (qd = v), 300)
    return () => clearTimeout(t)
  })

  function go(p: { target?: TipTarget | null; view?: 'all' | 'mine' | 'fav' }) {
    const s = new URLSearchParams()
    const t = p.target === undefined ? target : p.target
    const v = p.view ?? view
    if (t) s.set('target', targetParam(t))
    if (v !== 'all') s.set('view', v)
    router.go('/tips' + (s.size ? '?' + s : '') + (demo ? (s.size ? '&' : '?') + 'demo' : ''))
  }

  let list = $state<Tip[]>([])
  let cursor = $state<string | null>(null)
  let loading = $state(false)
  let err = $state('')
  async function load(more = false) {
    const key = JSON.stringify([target, kind, qd, sort, view, session.me?.id])
    loading = true
    err = ''
    try {
      const r = demo
        ? demoTips({ target, kind, q: qd, sort, view })
        : await api.tips({ target, kind, q: qd, sort, cursor: more ? cursor : null, anon: !session.me, ...(view === 'mine' && { author: session.me!.id }), ...(view === 'fav' && { favorite: true }) })
      if (key !== JSON.stringify([target, kind, qd, sort, view, session.me?.id])) return
      list = more ? [...list, ...r.tips] : r.tips
      cursor = r.cursor
    } catch (e) {
      err = (e as Error).message
    } finally {
      loading = false
    }
  }
  $effect(() => {
    void [target, kind, qd, sort, view, session.me]
    if (!session.ready) return
    if (view !== 'all' && !session.me && !demo) return void (list = [])
    untrack(() => load())
  })

  // 从消息、后台点进来的那一条：顶在最前面
  let pinned = $state<Tip | null>(null)
  $effect(() => {
    const id = tipId
    pinned = null
    if (id && !demo) api.tip(id).then((t) => id === tipId && (pinned = t), () => toast.show('这条 Tip 已经删除或下架了。', true))
  })
  const shown = $derived(list.filter((t) => t.id !== pinned?.id))

  const update = (t: Tip) => {
    list = list.map((x) => (x.id === t.id ? t : x))
    if (pinned?.id === t.id) pinned = t
  }
  let editing = $state<{ tip: Tip | null } | null>(null)
  let reporting = $state<Tip | null>(null)
  function write() {
    if (!session.me) return router.go(`/login?next=${encodeURIComponent(location.pathname + location.search)}`)
    if (!session.me.nickname) return toast.show('先到「我的」起个昵称，再来写。', true)
    editing = { tip: null }
  }
  function saved(t: Tip) {
    if (editing?.tip) update(t)
    else list = [t, ...list]
    editing = null
  }
  async function remove(t: Tip) {
    try {
      if (!demo) await api.deleteTip(t.id)
      list = list.filter((x) => x.id !== t.id)
      if (pinned?.id === t.id) pinned = null
      toast.show('已删除。')
    } catch (e) {
      toast.show((e as Error).message, true)
    }
  }

  // 按对象筛：搜名字挑一个
  let pickQ = $state('')
  const pickHits = $derived(pickQ.trim() ? allTargets.filter((t) => targetName(t).toLowerCase().includes(pickQ.trim().toLowerCase())).slice(0, 8) : [])
  const rateHref = $derived(target && (target.kind === 'operator' || target.kind === 'equipment') ? `/rate?${target.kind === 'equipment' ? 'kind=equipment&' : ''}name=${encodeURIComponent(target.id)}` : null)
</script>

<section class="hero">
  <div class="in">
    <h1>Tips<span class="term">Tips &amp; Pitfalls</span></h1>
    <p>卫戍协议的踩坑记录和实战小技巧：哪些搭配触发不了、哪个首领面前别放主力、什么时候该留钱。可以挂在干员、装备、盟约、首领、敌人、策略上，助手的图鉴里也能看到。觉得有用就点「有用」，发现已经不对了就点「已过时」。</p>
  </div>
</section>

<div class="in">
  <div class="bar">
    <div class="seg">
      <button class:on={view === 'all'} onclick={() => go({ view: 'all' })}>全部</button>
      <button class:on={view === 'mine'} onclick={() => go({ view: 'mine' })}>我写的</button>
      <button class:on={view === 'fav'} onclick={() => go({ view: 'fav' })}>收藏的</button>
    </div>
    <label class="search"><Icon name="search" size={15} /><input bind:value={q} placeholder="搜内容、作者、干员装备" /></label>
    <span class="sp"></span>
    <button class="btn primary" onclick={write}><Icon name="pencil" size={15} />写一条</button>
  </div>
  <div class="bar fl">
    {#each [null, 'pitfall', 'trick'] as k (k)}
      <button class="chip" class:on={kind === k} onclick={() => (kind = k as TipKind | null)}>{k ? KIND_LABEL[k as TipKind] : '全部类别'}</button>
    {/each}
    <span class="dv"></span>
    {#if target}
      <button class="chip on tgt" onclick={() => go({ target: null })} title="不再只看它">
        <img src={targetImage(target)} alt="" />{TARGET_LABEL[target.kind]} · {targetName(target)}<Icon name="close" size={12} />
      </button>
      {#if rateHref}<a class="rl" href={rateHref} use:link>看 {targetName(target)} 的评分 →</a>{/if}
    {:else}
      <div class="pick">
        <label class="search sm"><Icon name="search" size={13} /><input bind:value={pickQ} placeholder="只看某个干员、装备、首领…" /></label>
        {#if pickHits.length}
          <ul class="hits">
            {#each pickHits as t (t.kind + t.id)}
              <li><button onclick={() => ((pickQ = ''), go({ target: t }))}><img src={targetImage(t)} alt="" loading="lazy" /><span>{targetName(t)}</span><em>{TARGET_LABEL[t.kind]}</em></button></li>
            {/each}
          </ul>
        {/if}
      </div>
    {/if}
    <span class="sp"></span>
    {#if view === 'all'}
      <span class="lbl">排序</span>
      <button class="chip" class:on={sort === 'useful'} onclick={() => (sort = 'useful')}>最有用</button>
      <button class="chip" class:on={sort === 'new'} onclick={() => (sort = 'new')}>最新</button>
    {/if}
  </div>

  {#if view !== 'all' && session.ready && !session.me && !demo}
    <p class="empty">登录后看{view === 'mine' ? '自己写的' : '收藏的'} Tips。<a class="btn primary sm" href="/login?next={encodeURIComponent(location.pathname + location.search)}" use:link>登录</a></p>
  {:else}
    {#if err}<p class="err">{err} <button class="link" onclick={() => load()}>重试</button></p>{/if}
    <div class="list">
      {#if pinned}<TipCard tip={pinned} lit onchange={update} onedit={(t) => (editing = { tip: t })} onreport={(t) => (reporting = t)} ondelete={remove} />{/if}
      {#each shown as t (t.id)}
        <TipCard tip={t} onchange={update} onedit={(x) => (editing = { tip: x })} onreport={(x) => (reporting = x)} ondelete={remove} />
      {/each}
    </div>
    {#if !loading && !err && !shown.length && !pinned}
      <p class="empty">
        {view === 'mine' ? '还没写过。' : view === 'fav' ? '还没收藏过。' : qd || kind || target ? '没有符合条件的 Tips。' : '还没有 Tips。'}踩过的坑、发现的窍门都可以写一条。
      </p>
    {/if}
    {#if loading}<p class="muted more">加载中…</p>{:else if cursor}<button class="btn ghost more" onclick={() => load(true)}>更多</button>{/if}
    <p class="muted foot">「已过时」满 3 人或作者标了已修复的排到后面、变暗；按旧版本写的标「旧版本」，不隐藏。在助手里写的默认只存在自己电脑上，勾「共享到广场」才会出现在这里。</p>
  {/if}
</div>

{#if editing}
  <TipEditor tip={editing.tip} {target} onclose={() => (editing = null)} onsaved={saved} />
{/if}
{#if reporting}
  <ReportDialog target={{ kind: 'tip', id: reporting.id }} what={`${reporting.author.nickname}：${reporting.text}`} onclose={() => (reporting = null)} />
{/if}

<style>
  .in {
    width: min(1200px, 100% - 32px);
    margin: 0 auto;
  }
  .hero {
    padding: 36px 0 20px;
  }
  h1 {
    display: flex;
    align-items: baseline;
    gap: 12px;
    margin: 0 0 8px;
    font-size: 28px;
    letter-spacing: 0.08em;
  }
  h1 .term {
    font-size: 12px;
    font-weight: 400;
    letter-spacing: 0.04em;
    color: var(--mint);
  }
  .hero p {
    max-width: 760px;
    margin: 0;
    color: var(--fg-2);
    line-height: 1.7;
  }
  .bar {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 10px 14px;
    margin-bottom: 12px;
  }
  .bar.fl {
    gap: 8px;
    margin-bottom: 16px;
  }
  .seg {
    display: flex;
    gap: 2px;
  }
  .seg button {
    height: 32px;
    padding: 0 16px;
    font-size: 14px;
    color: var(--fg-2);
    background: var(--bg-2);
  }
  .seg button.on {
    color: var(--mint-ink);
    background: var(--mint);
    font-weight: 700;
  }
  .search {
    display: flex;
    align-items: center;
    gap: 6px;
    width: 240px;
    padding: 0 10px;
    color: var(--fg-4);
    background: var(--bg-1);
    box-shadow: inset 0 0 0 1px var(--line-soft, var(--line));
  }
  .search input {
    flex: 1;
    min-width: 0;
    height: 32px;
    padding: 0;
    background: none;
    border: 0;
  }
  .search.sm input {
    height: 28px;
    font-size: 13px;
  }
  .sp {
    flex: 1;
  }
  .dv {
    width: 1px;
    height: 18px;
    background: var(--line);
  }
  .chip {
    display: inline-flex;
    align-items: center;
    gap: 5px;
    height: 28px;
    padding: 0 12px;
    font-size: 13px;
    color: var(--fg-2);
    background: var(--bg-2);
  }
  .chip.on {
    color: var(--mint-ink);
    background: var(--mint);
    font-weight: 700;
  }
  .chip.tgt {
    padding-left: 3px;
  }
  .chip img {
    width: 22px;
    height: 22px;
    object-fit: cover;
  }
  .rl {
    font-size: 13px;
    color: var(--mint);
  }
  .rl:hover {
    text-decoration: underline;
  }
  .lbl {
    font-size: 12px;
    color: var(--fg-4);
  }
  .pick {
    position: relative;
  }
  .hits {
    position: absolute;
    top: 100%;
    left: 0;
    z-index: 10;
    width: 260px;
    margin: 2px 0 0;
    padding: 2px;
    list-style: none;
    background: var(--bg-1);
    box-shadow:
      inset 0 0 0 1px var(--line),
      0 8px 20px rgb(0 0 0 / 0.5);
  }
  .hits button {
    display: flex;
    align-items: center;
    gap: 8px;
    width: 100%;
    height: 32px;
    padding: 0 8px;
    font-size: 13px;
    text-align: left;
    color: var(--fg-2);
  }
  .hits img {
    width: 22px;
    height: 22px;
    object-fit: cover;
  }
  .hits span {
    flex: 1;
  }
  .hits em {
    font-style: normal;
    font-size: 11px;
    color: var(--fg-4);
  }
  .hits button:hover {
    color: var(--fg-1);
    background: var(--bg-3);
  }
  .list {
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(380px, 1fr));
    align-items: start;
    gap: 10px;
  }
  .empty {
    display: flex;
    align-items: center;
    justify-content: center;
    gap: 12px;
    padding: 40px 0;
    color: var(--fg-3);
    text-align: center;
  }
  .more {
    display: flex;
    margin: 16px auto 0;
  }
  .foot {
    margin: 24px 0 40px;
    font-size: 12px;
    line-height: 1.7;
  }
  .link {
    color: var(--mint);
  }
  @media (max-width: 640px) {
    .list {
      grid-template-columns: 1fr;
    }
    .search {
      width: 100%;
    }
  }
</style>
