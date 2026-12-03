<script lang="ts">
  import { api, TIP_STALE_AT, type Tip, type TipTarget } from '../api'
  import { ago } from '../data'
  import { link, router } from '../router.svelte'
  import { session, toast } from '../session.svelte'
  import { KIND_LABEL, changedSince, isOld, targetExists, targetImage, targetName, targetParam } from '../tips'
  import Icon from './Icon.svelte'

  // 网站上的一条 Tip（436）。互动要登录，没登录先去登录页、回来再点。onchange 把最新的交给列表；onedit 交给编辑弹窗
  let { tip, lit = false, onchange, onedit, onreport, ondelete }: {
    tip: Tip
    lit?: boolean
    onchange: (t: Tip) => void
    onedit: (t: Tip) => void
    onreport: (t: Tip) => void
    ondelete: (t: Tip) => void
  } = $props()
  const old = $derived(isOld(tip.gameVersion))
  const changed = $derived(old ? changedSince(tip.gameVersion, tip.targets) : [])
  let busy = $state(false)
  let armed = $state(false)

  async function act(f: () => Promise<Partial<Tip>>, nickname = false) {
    if (!session.me) return router.go(`/login?next=${encodeURIComponent(location.pathname + location.search)}`)
    if (nickname && !session.me.nickname) return toast.show('先到「我的」起个昵称。', true)
    busy = true
    try {
      onchange({ ...tip, ...(await f()) })
    } catch (e) {
      toast.show((e as Error).message, true)
    } finally {
      busy = false
    }
  }
  const like = () => act(() => api.likeTip(tip.id, !tip.liked), true)
  const fav = () => act(async () => ({ ...(await api.favoriteTip(tip.id, !tip.favorited)), favorites: tip.favorites + (tip.favorited ? -1 : 1) }))
  const outdated = () => act(() => api.outdatedTip(tip.id, !tip.outdatedMine))
  const confirmNow = () => act(async () => (toast.show('已按当前版本确认。'), api.updateTip(tip.id, { confirm: true, fixed: false })))
  const fixed = () => act(() => api.updateTip(tip.id, { fixed: !tip.fixed }))
  function del() {
    if (!armed) {
      armed = true
      setTimeout(() => (armed = false), 3000)
      return
    }
    ondelete(tip)
  }
  const href = (t: TipTarget) => `/tips?target=${encodeURIComponent(targetParam(t))}`
</script>

<article class="tip k-{tip.kind}" class:stale={tip.stale} class:lit>
  <header>
    <span class="kd">{KIND_LABEL[tip.kind]}</span>
    <b class="by">{tip.mine ? '我' : tip.author.nickname}</b>
    <span class="t">{ago(tip.createdAt)}</span>
    <span class="sp"></span>
    {#if tip.stale}<span class="st" title={tip.fixed ? '作者标了已修复 / 已过时' : `${tip.outdated} 人反馈已过时`}>可能已过时</span>{/if}
    {#if old}<span class="ver" title="按 {tip.gameVersion} 写的；之后的版本可能已经变了">旧版本 · {tip.gameVersion}</span>{/if}
  </header>
  <p class="tx ugc">{tip.text}</p>
  {#if tip.targets.length}
    <div class="tgs">
      {#each tip.targets as t (t.kind + t.id)}
        {@const ok = targetExists(t)}
        <a class="tg" class:gone={!ok} class:cov={t.kind === 'covenant'} href={href(t)} use:link title="看挂在{targetName(t)}上的 Tips">
          {#if ok}<img src={targetImage(t)} alt="" loading="lazy" />{/if}<span>{targetName(t)}</span>
        </a>
      {/each}
    </div>
  {/if}
  {#if changed.length}
    <p class="chg"><Icon name="warn" size={13} />{changed.join('、')} 在 {tip.gameVersion} 之后改过，先核对再用。</p>
  {/if}
  <footer>
    <button class="act" class:on={tip.liked} disabled={busy} onclick={like} title={tip.liked ? '取消「有用」' : '这条有用'}>
      <Icon name={tip.liked ? 'thumbFill' : 'thumb'} size={14} />有用{#if tip.likes}<b>{tip.likes}</b>{/if}
    </button>
    {#if tip.mine}
      {#if tip.favorites}<span class="cnt"><Icon name="starLine" size={13} />{tip.favorites} 人收藏</span>{/if}
      {#if tip.outdated}<span class="cnt w"><Icon name="history" size={13} />{tip.outdated} 人反馈过时</span>{/if}
      <span class="sp"></span>
      {#if old || tip.outdated || tip.stale}<button class="act" disabled={busy} onclick={confirmNow} title="去掉「旧版本」标记，清掉过时反馈"><Icon name="check" size={14} />按当前版本确认</button>{/if}
      <button class="act" disabled={busy} onclick={fixed}><Icon name="history" size={14} />{tip.fixed ? '取消已修复' : '标为已修复'}</button>
      <button class="act" onclick={() => onedit(tip)}><Icon name="pencil" size={14} />编辑</button>
      <button class="act" class:danger={armed} onclick={del}><Icon name="trash" size={14} />{armed ? '确认删除' : '删除'}</button>
    {:else}
      <button class="act" class:on={tip.favorited} disabled={busy} onclick={fav} title="收藏后在助手的「我的错题本」里也能看到">
        <Icon name={tip.favorited ? 'star' : 'starLine'} size={14} />{tip.favorited ? '已收藏' : '收藏'}
      </button>
      <button class="act w" class:on={tip.outdatedMine} disabled={busy} onclick={outdated} title={tip.outdatedMine ? '撤回反馈' : `觉得已经不对了（满 ${TIP_STALE_AT} 人会排到后面）`}>
        <Icon name="history" size={14} />{tip.outdatedMine ? '已反馈过时' : '已过时'}{#if tip.outdated}<b>{tip.outdated}</b>{/if}
      </button>
      <span class="sp"></span>
      <button class="act rep" onclick={() => onreport(tip)} title="举报"><Icon name="flag" size={13} /></button>
    {/if}
  </footer>
</article>

<style>
  .tip {
    --kc: #f2b8ba;
    --kc-rgb: 242 184 186;
    display: flex;
    flex-direction: column;
    gap: 8px;
    padding: 12px 14px;
    background: var(--bg-1);
    box-shadow: inset 0 0 0 1px var(--line-soft, var(--line));
    transition: background 120ms, opacity 120ms;
  }
  .k-trick {
    --kc: var(--mint);
    --kc-rgb: var(--mint-rgb);
  }
  .tip:hover {
    background: var(--bg-2);
  }
  .lit {
    box-shadow: inset 0 0 0 1px var(--mint);
  }
  .stale {
    opacity: 0.6;
  }
  .stale:hover {
    opacity: 1;
  }
  header,
  footer {
    display: flex;
    align-items: center;
    flex-wrap: wrap;
    gap: 4px 8px;
    font-size: 12px;
    color: var(--fg-4);
  }
  .kd {
    padding: 1px 6px;
    font-size: 12px;
    font-weight: 700;
    color: var(--kc);
    background: rgb(var(--kc-rgb) / 0.14);
    box-shadow: inset 0 0 0 1px rgb(var(--kc-rgb) / 0.5);
  }
  .by {
    font-size: 13px;
    color: var(--fg-2);
  }
  .sp {
    flex: 1;
  }
  .ver,
  .st {
    padding: 1px 6px;
    white-space: nowrap;
  }
  .ver {
    color: var(--gold);
    box-shadow: inset 0 0 0 1px color-mix(in srgb, var(--gold) 55%, transparent);
  }
  .st {
    color: var(--fg-3);
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .tx {
    margin: 0;
    font-size: 14px;
    line-height: 1.7;
    color: var(--fg-1);
    white-space: pre-wrap;
    word-break: break-word;
  }
  .tgs {
    display: flex;
    flex-wrap: wrap;
    gap: 6px;
  }
  .tg {
    display: inline-flex;
    align-items: center;
    gap: 5px;
    height: 24px;
    padding: 0 8px 0 2px;
    font-size: 12px;
    color: var(--fg-2);
    background: var(--bg-3);
  }
  .tg img {
    width: 20px;
    height: 20px;
    object-fit: cover;
  }
  .tg.cov img {
    object-fit: contain;
  }
  .tg.gone {
    padding-left: 8px;
    color: var(--fg-4);
    text-decoration: line-through;
  }
  .tg:hover {
    color: var(--fg-0, var(--fg-1));
    background: var(--bg-4);
  }
  .chg {
    display: flex;
    align-items: flex-start;
    gap: 5px;
    margin: 0;
    font-size: 12px;
    line-height: 1.6;
    color: var(--gold);
  }
  .act {
    display: inline-flex;
    align-items: center;
    gap: 4px;
    height: 26px;
    padding: 0 8px;
    font-size: 12px;
    color: var(--fg-3);
  }
  .act:first-child {
    margin-left: -8px;
  }
  .act b {
    font-weight: 700;
  }
  .act:hover:not(:disabled) {
    color: var(--fg-1);
    background: var(--bg-3);
  }
  .act.on {
    color: var(--mint);
  }
  .act.w.on,
  .cnt.w {
    color: var(--gold);
  }
  .act.danger {
    color: #fff;
    background: var(--red);
  }
  .cnt {
    display: inline-flex;
    align-items: center;
    gap: 3px;
  }
</style>
