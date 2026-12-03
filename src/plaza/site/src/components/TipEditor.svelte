<script lang="ts">
  import { api, type Tip, type TipKind, type TipTarget } from '../api'
  import { toast } from '../session.svelte'
  import { KIND_LABEL, MAX_TARGETS, MAX_TEXT, TARGET_LABEL, allTargets, currentGameVersion, isOld, sameTarget, targetImage, targetName } from '../tips'
  import Icon from './Icon.svelte'

  // 写 / 改一条 Tip（436）。网站上写的直接公开到广场（网站没有本机错题本）
  let { tip = null, target = null, onclose, onsaved }: { tip?: Tip | null; target?: TipTarget | null; onclose: () => void; onsaved: (t: Tip) => void } = $props()
  let kind = $state<TipKind>(tip?.kind ?? 'pitfall')
  let text = $state(tip?.text ?? '')
  let targets = $state<TipTarget[]>(tip ? [...tip.targets] : target ? [target] : [])
  let confirm = $state(!!tip && isOld(tip.gameVersion))
  let q = $state('')
  let busy = $state(false)
  let err = $state('')
  const len = $derived([...text.trim()].length)
  const hits = $derived(
    q.trim()
      ? allTargets.filter((t) => !targets.some((x) => sameTarget(x, t)) && targetName(t).toLowerCase().includes(q.trim().toLowerCase())).slice(0, 8)
      : [],
  )
  const KINDS: { id: TipKind; hint: string }[] = [
    { id: 'pitfall', hint: '机制冲突、容易翻车的地方' },
    { id: 'trick', hint: '站位、运营、搭配的小窍门' },
  ]
  async function save() {
    busy = true
    err = ''
    try {
      const body = { kind, text: text.trim(), targets }
      const t = tip ? await api.updateTip(tip.id, { ...body, ...(confirm && { confirm: true as const }) }) : await api.createTip(body)
      toast.show(tip ? '已保存。' : '已发布，谢谢分享。')
      onsaved(t)
    } catch (e) {
      err = (e as Error).message
    } finally {
      busy = false
    }
  }
</script>

<svelte:window onkeydown={(e) => e.key === 'Escape' && onclose()} />

<!-- svelte-ignore a11y_click_events_have_key_events, a11y_no_static_element_interactions -->
<div class="mask" onclick={(e) => e.target === e.currentTarget && onclose()}>
  <div class="dlg" role="dialog" aria-modal="true" aria-label={tip ? '编辑 Tip' : '写一条 Tip'}>
    <div class="hd">
      <b><Icon name="bulb" size={17} />{tip ? '编辑 Tip' : '写一条 Tip'}</b>
      <button class="x" onclick={onclose} title="关闭"><Icon name="close" size={16} /></button>
    </div>
    <div class="kinds" role="radiogroup" aria-label="类别">
      {#each KINDS as k (k.id)}
        <button class="kd k-{k.id}" class:on={kind === k.id} role="radio" aria-checked={kind === k.id} onclick={() => (kind = k.id)}><b>{KIND_LABEL[k.id]}</b><span>{k.hint}</span></button>
      {/each}
    </div>
    <label class="txt">
      <textarea class="ugc" bind:value={text} rows="5" placeholder={kind === 'pitfall' ? '例：塔露拉带双模机械臂触发不了侵蚀损伤，别给她带。' : '例：叙拉古 6 人后德克萨斯放路口第一格，叠层吃得最快。'}></textarea>
      <span class="cnt" class:over={len > MAX_TEXT}>{len}/{MAX_TEXT}</span>
    </label>
    <div class="lab"><b>挂在</b><span>最多 {MAX_TARGETS} 个，挂了的在它们的 Tips 和助手的图鉴里都能看到；不挂就是「通用」</span></div>
    {#if targets.length}
      <div class="picked">
        {#each targets as t, i (t.kind + t.id)}
          <span class="pk"><img src={targetImage(t)} alt="" /><em>{TARGET_LABEL[t.kind]}</em>{targetName(t)}<button onclick={() => targets.splice(i, 1)} aria-label="去掉"><Icon name="close" size={12} /></button></span>
        {/each}
      </div>
    {/if}
    {#if targets.length < MAX_TARGETS}
      <label class="find"><Icon name="search" size={15} /><input bind:value={q} placeholder="搜干员、装备、盟约、首领、敌人、策略" /></label>
      {#if hits.length}
        <ul class="hits">
          {#each hits as t (t.kind + t.id)}
            <li><button onclick={() => (targets.push(t), (q = ''))}><img src={targetImage(t)} alt="" loading="lazy" /><span>{targetName(t)}</span><em>{TARGET_LABEL[t.kind]}</em></button></li>
          {/each}
        </ul>
      {/if}
    {/if}
    {#if tip && isOld(tip.gameVersion)}
      <label class="opt"><input type="checkbox" bind:checked={confirm} /><span>按当前版本 {currentGameVersion} 确认：去掉「旧版本」标记，清掉别人的过时反馈</span></label>
    {/if}
    {#if err}<p class="err">{err}</p>{/if}
    <div class="ft">
      <span class="muted">{tip ? '' : '发布后所有人可见，署你的昵称。'}</span>
      <button class="btn ghost sm" onclick={onclose}>取消</button>
      <button class="btn primary sm" disabled={!len || len > MAX_TEXT || busy} onclick={save}>{busy ? '保存中…' : tip ? '保存' : '发布'}</button>
    </div>
  </div>
</div>

<style>
  .mask {
    position: fixed;
    inset: 0;
    z-index: 90;
    display: grid;
    place-items: center;
    padding: 16px;
    background: rgb(0 0 0 / 0.55);
    animation: fade 120ms ease-out;
  }
  @keyframes fade {
    from {
      opacity: 0;
    }
  }
  .dlg {
    position: relative;
    display: flex;
    flex-direction: column;
    gap: 10px;
    width: min(520px, 100%);
    max-height: calc(100vh - 32px);
    overflow-y: auto;
    padding: 16px 18px 14px;
    background:
      var(--noise),
      linear-gradient(180deg, #23262a, #191b1e);
    box-shadow:
      inset 0 0 0 1px #3a3e43,
      0 12px 32px rgb(0 0 0 / 0.6);
  }
  .dlg::before {
    content: '';
    position: absolute;
    top: 0;
    left: 12px;
    width: 48px;
    height: 2px;
    background: var(--mint);
    box-shadow: var(--mint-glow);
  }
  .hd {
    display: flex;
    align-items: center;
    justify-content: space-between;
  }
  .hd b {
    display: flex;
    align-items: center;
    gap: 6px;
    font-size: 16px;
  }
  .x {
    display: grid;
    place-items: center;
    width: 28px;
    height: 28px;
    color: var(--fg-3);
  }
  .x:hover {
    color: var(--fg-1);
  }
  .kinds {
    display: grid;
    grid-template-columns: 1fr 1fr;
    gap: 8px;
  }
  .kd {
    --kc: #f2b8ba;
    --kc-rgb: 242 184 186;
    display: grid;
    gap: 2px;
    padding: 8px 12px;
    text-align: left;
    background: var(--bg-2);
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .k-trick {
    --kc: var(--mint);
    --kc-rgb: var(--mint-rgb);
  }
  .kd b {
    font-size: 14px;
    color: var(--fg-2);
  }
  .kd span {
    font-size: 12px;
    color: var(--fg-4);
  }
  .kd.on {
    background: rgb(var(--kc-rgb) / 0.12);
    box-shadow: inset 0 0 0 1px rgb(var(--kc-rgb) / 0.7);
  }
  .kd.on b {
    color: var(--kc);
  }
  .txt {
    position: relative;
    display: grid;
  }
  textarea {
    resize: vertical;
    min-height: 110px;
    padding-bottom: 22px;
    line-height: 1.7;
  }
  .cnt {
    position: absolute;
    right: 10px;
    bottom: 6px;
    font-size: 11px;
    color: var(--fg-4);
  }
  .cnt.over {
    color: #f2b8ba;
  }
  .lab {
    display: flex;
    align-items: baseline;
    gap: 8px;
    font-size: 12px;
    color: var(--fg-4);
  }
  .lab b {
    flex: none;
    font-size: 14px;
    color: var(--fg-2);
  }
  .picked {
    display: flex;
    flex-wrap: wrap;
    gap: 6px;
  }
  .pk {
    display: inline-flex;
    align-items: center;
    gap: 5px;
    height: 28px;
    padding-left: 3px;
    font-size: 13px;
    background: var(--bg-3);
  }
  .pk img,
  .hits img {
    width: 22px;
    height: 22px;
    object-fit: cover;
  }
  .pk em,
  .hits em {
    font-style: normal;
    font-size: 11px;
    color: var(--fg-4);
  }
  .pk button {
    display: grid;
    place-items: center;
    width: 26px;
    height: 28px;
    color: var(--fg-4);
  }
  .pk button:hover {
    color: var(--fg-1);
  }
  .find {
    display: flex;
    align-items: center;
    gap: 6px;
    padding: 0 10px;
    color: var(--fg-4);
    background: var(--bg-1);
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .find input {
    flex: 1;
    height: 34px;
    padding: 0;
    background: none;
    border: 0;
  }
  .hits {
    display: grid;
    margin: -6px 0 0;
    padding: 2px;
    list-style: none;
    background: var(--bg-1);
    box-shadow: inset 0 0 0 1px var(--line);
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
  .hits button span {
    flex: 1;
  }
  .hits button:hover {
    color: var(--fg-1);
    background: var(--bg-3);
  }
  .opt {
    display: flex;
    align-items: flex-start;
    gap: 8px;
    font-size: 13px;
    color: var(--fg-2);
  }
  .opt input {
    margin-top: 3px;
    padding: 0;
  }
  .ft {
    display: flex;
    align-items: center;
    gap: 8px;
  }
  .ft .muted {
    flex: 1;
    font-size: 12px;
  }
</style>
