<script lang="ts">
  import { sheet } from '../lib/sheet'
  import { fade } from 'svelte/transition'
  import { app } from '../lib/state.svelte'
  import { plaza, REPORT_REASONS, type ReportReason } from '../lib/plaza.svelte'
  import { opMatches } from '../lib/opsearch'
  import { currentGameVersion } from '../lib/share-version'
  import { tips, KIND_LABEL, MAX_TARGETS, MAX_TEXT, TARGET_LABEL, isOld, sameTarget, targetImage, targetName } from '../lib/tips.svelte'
  import type { TipKind, TipTarget } from '../lib/api'
  import BondIcon from './BondIcon.svelte'
  import Icon from './Icon.svelte'

  // Tips（436）的底部面板：写 / 改一条，或者举报一条。盖在详情面板上面（详情里点「写一条」时详情还开着）
  const d = $derived(tips.draft)
  const rep = $derived(tips.reporting)
  const open = $derived(!!d || !!rep)
  let err = $state('')
  let busy = $state(false)
  let q = $state('')
  let reason = $state<ReportReason | null>(null)
  let detail = $state('')
  $effect(() => {
    void d
    void rep
    err = ''
    q = ''
    reason = null
    detail = ''
  })
  const close = () => {
    tips.draft = null
    tips.reporting = null
  }

  const KINDS: { id: TipKind; hint: string }[] = [
    { id: 'pitfall', hint: '机制冲突、容易翻车的地方' },
    { id: 'trick', hint: '站位、运营、搭配的小窍门' },
  ]
  const len = $derived(d ? [...d.text.trim()].length : 0)
  const remoteOnly = $derived(!!d?.remote && !d.local)
  const draftOld = $derived(!!d && !!(d.local || d.remote) && isOld(d.remote?.gameVersion ?? d.local!.gameVersion))

  // 挂载对象搜索：干员、装备、盟约、首领、敌人、策略一起搜，最多列 8 个
  const all: TipTarget[] = [
    ...app.catalog.operators.map((o) => ({ kind: 'operator' as const, id: o.name })),
    ...app.catalog.equipment.map((e) => ({ kind: 'equipment' as const, id: e.name })),
    ...app.catalog.covenants.map((c) => ({ kind: 'covenant' as const, id: c.id })),
    ...app.catalog.bosses.map((b) => ({ kind: 'boss' as const, id: b.id })),
    ...app.catalog.strategies.map((s) => ({ kind: 'strategy' as const, id: s.id })),
    ...app.catalog.enemies.filter((e) => e.level !== 'BOSS').map((e) => ({ kind: 'enemy' as const, id: e.id })),
  ]
  const hits = $derived(
    q.trim() && d
      ? all.filter((t) => !d.targets.some((x) => sameTarget(x, t)) && (t.kind === 'operator' ? opMatches(t.id, q) : targetName(t).includes(q.trim()))).slice(0, 8)
      : [],
  )
  function add(t: TipTarget) {
    d!.targets.push(t)
    q = ''
  }

  async function save() {
    busy = true
    err = ''
    try {
      const shareNew = d!.share && !d!.local?.sharedId && !d!.remote
      if (await tips.save(d!)) {
        app.showToast(remoteOnly || d!.share ? (shareNew ? '已保存，并共享到广场' : '已保存，广场上的也更新了') : '已存进我的错题本')
        tips.draft = null
      }
    } catch (e) {
      err = (e as Error).message
    } finally {
      busy = false
    }
  }
  async function sendReport() {
    busy = true
    err = ''
    try {
      if (await tips.report(rep!, reason!, detail)) {
        tips.reporting = null
        app.showToast('已收到举报，管理员会尽快处理')
      }
    } catch (e) {
      err = (e as Error).message
    } finally {
      busy = false
    }
  }
  const reasons = (Object.keys(REPORT_REASONS) as ReportReason[]).filter((r) => r !== 'broken')
</script>

<svelte:window onkeydown={(e) => open && e.key === 'Escape' && (e.stopImmediatePropagation(), close())} />

{#snippet face(t: TipTarget)}
  {@const img = targetImage(t)}
  {#if t.kind === 'covenant'}<BondIcon id={t.id} size={18} />{:else if img}<img src={img} alt="" loading="lazy" />{/if}
{/snippet}

{#if open}
  <div class="scrim" transition:fade={{ duration: 160 }} onclick={close} role="presentation"></div>
  <aside class="sheet win" transition:sheet={{ y: 320, duration: 240 }}>
    {#if rep}
      <header>
        <span class="hi"><Icon name="flag" size={16} /></span>
        <h3>举报 Tip</h3>
        <button class="x" onclick={close} aria-label="关闭"><Icon name="close" size={16} /></button>
      </header>
      <div class="scroll">
        <p class="what">{rep.author.nickname}：{rep.text}</p>
        <div class="rs" role="radiogroup" aria-label="举报理由">
          {#each reasons as r (r)}
            <button class="r" class:on={reason === r} role="radio" aria-checked={reason === r} onclick={() => (reason = r)}><i class="dot"></i>{REPORT_REASONS[r]}</button>
          {/each}
        </div>
        <textarea class="small" bind:value={detail} maxlength="200" placeholder="补充说明（选填）"></textarea>
        <p class="hint">举报不会公开，只有管理员能看到。{plaza.me ? '' : '提交前要先登录阵容广场。'}</p>
      </div>
      <footer>
        {#if err}<p class="err">{err}</p>{/if}
        <button class="ghost" onclick={close}>取消</button>
        <span class="sp"></span>
        <button class="primary" disabled={!reason || busy || plaza.loggingIn} onclick={sendReport}>{busy ? '提交中…' : '提交'}</button>
      </footer>
    {:else if d}
      <header>
        <span class="hi"><Icon name="bulb" size={16} /></span>
        <h3>{d.local || d.remote ? '编辑 Tip' : '写一条 Tip'}</h3>
        <button class="x" onclick={close} aria-label="关闭"><Icon name="close" size={16} /></button>
      </header>
      <div class="scroll">
        <div class="kinds" role="radiogroup" aria-label="类别">
          {#each KINDS as k (k.id)}
            <button class="kd k-{k.id}" class:on={d.kind === k.id} role="radio" aria-checked={d.kind === k.id} onclick={() => (d.kind = k.id)}>
              <b>{KIND_LABEL[k.id]}</b><span>{k.hint}</span>
            </button>
          {/each}
        </div>

        <label class="txt">
          <textarea bind:value={d.text} rows="4" placeholder={d.kind === 'pitfall' ? '例：塔露拉带双模机械臂触发不了侵蚀损伤，别给她带。' : '例：叙拉古 6 人后德克萨斯放路口第一格，叠层吃得最快。'}></textarea>
          <span class="cnt" class:over={len > MAX_TEXT}>{len}/{MAX_TEXT}</span>
        </label>

        <div class="lab"><b>挂在</b><span>最多 {MAX_TARGETS} 个，挂了的在它们的详情里都能看到；不挂就是「通用」</span></div>
        {#if d.targets.length}
          <div class="picked">
            {#each d.targets as t, i (t.kind + t.id)}
              <span class="pk">
                {@render face(t)}<em>{TARGET_LABEL[t.kind]}</em>{targetName(t)}
                <button onclick={() => d.targets.splice(i, 1)} aria-label="去掉 {targetName(t)}"><Icon name="close" size={12} /></button>
              </span>
            {/each}
          </div>
        {/if}
        {#if d.targets.length < MAX_TARGETS}
          <div class="find">
            <span class="si"><Icon name="search" size={14} /></span>
            <input bind:value={q} placeholder="搜干员、装备、盟约、首领、敌人、策略" />
          </div>
          {#if hits.length}
            <ul class="hits">
              {#each hits as t (t.kind + t.id)}
                <li><button onclick={() => add(t)}>{@render face(t)}<span>{targetName(t)}</span><em>{TARGET_LABEL[t.kind]}</em></button></li>
              {/each}
            </ul>
          {:else if q.trim()}
            <p class="hint">没找到「{q.trim()}」。</p>
          {/if}
        {/if}

        {#if draftOld}
          <button class="opt" class:on={d.confirm} role="checkbox" aria-checked={d.confirm} onclick={() => (d.confirm = !d.confirm)}>
            <i class="box"><Icon name="check" size={11} /></i>
            <span><b>按当前版本 {currentGameVersion} 确认</b>这条是按 {d.remote?.gameVersion ?? d.local!.gameVersion} 写的；确认后去掉「旧版」标记{d.remote || d.local?.sharedId ? '，清掉别人的过时反馈' : ''}。</span>
          </button>
        {/if}

        {#if remoteOnly}
          <p class="hint">这条是在网站上写的，只在广场上，改了马上生效。</p>
        {:else}
          <button class="opt" class:on={d.share} role="checkbox" aria-checked={d.share} onclick={() => (d.share = !d.share)}>
            <i class="box"><Icon name="check" size={11} /></i>
            <span>
              <b>共享到广场</b>
              {#if d.share}
                别人能在图鉴和广场的 Tips 里看到，署名{plaza.me?.nickname ? `「${plaza.me.nickname}」` : '你的广场昵称'}；我的错题本里也留一份。
              {:else}
                不勾只存在这台电脑的错题本里，别人看不到；登录广场并打开云同步后跟着账号走。
              {/if}
            </span>
          </button>
          {#if d.local?.sharedId && !d.share}<p class="hint warn">保存后广场上的这条会删掉，有用数和收藏一起清零。</p>{/if}
        {/if}
      </div>
      <footer>
        {#if err}<p class="err">{err}</p>{/if}
        <button class="ghost" onclick={close}>取消</button>
        <span class="sp"></span>
        <button class="primary" disabled={!len || len > MAX_TEXT || busy || plaza.loggingIn} onclick={save}>
          {busy || plaza.loggingIn ? '保存中…' : d.share && !d.local?.sharedId && !d.remote ? '保存并共享' : '保存'}
        </button>
      </footer>
    {/if}
  </aside>
{/if}

<style>
  .scrim {
    position: absolute;
    inset: 0;
    background: var(--scrim);
    z-index: 40;
  }
  .sheet {
    position: absolute;
    left: 0;
    right: 0;
    bottom: 0;
    max-height: 86%;
    overflow: hidden;
    z-index: 41;
    display: flex;
    flex-direction: column;
    background:
      var(--noise),
      linear-gradient(180deg, var(--sheet-top), var(--sheet-bottom) 120px);
    box-shadow:
      0 -1px 0 var(--line),
      0 -12px 30px rgb(var(--shade-rgb) / 0.6);
  }
  .sheet::before {
    content: '';
    position: absolute;
    top: 0;
    left: 12px;
    width: 64px;
    height: 2px;
    background: var(--mint);
    box-shadow: var(--mint-glow);
  }
  header {
    display: flex;
    align-items: center;
    gap: 8px;
  }
  .hi {
    display: grid;
    color: var(--mint);
  }
  h3 {
    margin: 0;
    font-size: var(--fs-xl);
  }
  .x {
    margin-left: auto;
    width: 28px;
    height: 28px;
    display: grid;
    place-items: center;
    color: var(--fg-3);
  }
  .x:hover {
    color: var(--fg-1);
    background: var(--bg-4);
  }
  .scroll {
    display: flex;
    flex-direction: column;
    gap: 8px;
  }
  .kinds {
    display: grid;
    grid-template-columns: 1fr 1fr;
    gap: 6px;
  }
  .kd {
    --kc: var(--red-fg);
    --kc-rgb: var(--red-fg-rgb);
    display: grid;
    gap: 2px;
    padding: 7px 10px;
    text-align: left;
    background: var(--bg-2);
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .k-trick {
    --kc: var(--mint);
    --kc-rgb: var(--mint-rgb);
  }
  .kd b {
    font-size: var(--fs-md);
    color: var(--fg-2);
  }
  .kd span {
    font-size: var(--fs-sm);
    color: var(--fg-4);
  }
  .kd:hover {
    background: var(--bg-3);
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
    resize: none;
    padding: 8px 8px 20px;
    font: inherit;
    font-size: var(--fs-base);
    line-height: 1.6;
    color: var(--fg-1);
    background: var(--bg-1);
    border: 0;
    outline: 0;
    box-shadow: inset 0 0 0 1px var(--line);
    user-select: text;
    field-sizing: content;
    min-height: 92px;
    max-height: 220px;
  }
  textarea.small {
    min-height: 52px;
    padding-bottom: 8px;
  }
  textarea:focus {
    box-shadow: inset 0 0 0 1px var(--mint-lo);
  }
  textarea::placeholder {
    color: var(--fg-4);
  }
  .cnt {
    position: absolute;
    right: 8px;
    bottom: 4px;
    font-size: var(--fs-xs);
    color: var(--fg-4);
    pointer-events: none;
  }
  .cnt.over {
    color: var(--red-fg);
  }
  .lab {
    display: flex;
    align-items: baseline;
    gap: 8px;
    margin-top: 2px;
    font-size: var(--fs-sm);
    color: var(--fg-4);
  }
  .lab b {
    flex: none;
    font-size: var(--fs-base);
    color: var(--fg-2);
  }
  .picked {
    display: flex;
    flex-wrap: wrap;
    gap: 4px;
  }
  .pk {
    display: inline-flex;
    align-items: center;
    gap: 4px;
    height: 24px;
    padding-left: 3px;
    font-size: var(--fs-base);
    color: var(--fg-1);
    background: var(--bg-3);
  }
  .pk img,
  .hits img {
    width: 18px;
    height: 18px;
    object-fit: cover;
  }
  .pk em,
  .hits em {
    font-style: normal;
    font-size: var(--fs-xs);
    color: var(--fg-4);
  }
  .pk button {
    width: 22px;
    height: 24px;
    display: grid;
    place-items: center;
    color: var(--fg-4);
  }
  .pk button:hover {
    color: var(--fg-1);
    background: var(--bg-4);
  }
  .find {
    position: relative;
    display: flex;
  }
  .si {
    position: absolute;
    left: 8px;
    top: 7px;
    color: var(--fg-4);
  }
  .find input {
    flex: 1;
    height: 28px;
    padding: 0 8px 0 28px;
    font: inherit;
    font-size: var(--fs-base);
    color: var(--fg-1);
    background: var(--bg-1);
    border: 0;
    outline: 0;
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .find input:focus {
    box-shadow: inset 0 0 0 1px var(--mint-lo);
  }
  .hits {
    list-style: none;
    margin: -4px 0 0;
    padding: 2px;
    display: grid;
    background: var(--bg-1);
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .hits button {
    width: 100%;
    display: flex;
    align-items: center;
    gap: 6px;
    height: 28px;
    padding: 0 8px;
    font-size: var(--fs-base);
    text-align: left;
    color: var(--fg-2);
  }
  .hits button span {
    flex: 1;
  }
  .hits button:hover {
    color: var(--fg-0);
    background: var(--bg-3);
  }
  .opt {
    display: flex;
    align-items: flex-start;
    gap: 8px;
    padding: 8px 10px;
    text-align: left;
    font-size: var(--fs-sm);
    line-height: 1.5;
    color: var(--fg-3);
    background: var(--bg-2);
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .opt b {
    display: block;
    font-size: var(--fs-base);
    color: var(--fg-1);
  }
  .opt.on {
    background: rgb(var(--mint-rgb) / 0.08);
    box-shadow: inset 0 0 0 1px var(--mint-lo);
  }
  .box {
    flex: none;
    margin-top: 2px;
    width: 14px;
    height: 14px;
    display: grid;
    place-items: center;
    color: transparent;
    box-shadow: inset 0 0 0 1px var(--fg-4);
  }
  .on .box {
    color: var(--mint-ink);
    background: var(--mint);
    box-shadow: none;
  }
  .hint {
    margin: 0;
    font-size: var(--fs-sm);
    line-height: 1.5;
    color: var(--fg-4);
  }
  .hint.warn {
    color: var(--gold);
  }
  .what {
    margin: 0;
    padding: 6px 8px;
    font-size: var(--fs-base);
    line-height: 1.5;
    color: var(--fg-2);
    white-space: pre-wrap;
    background: var(--bg-2);
  }
  .rs {
    display: grid;
    gap: 2px;
  }
  .r {
    display: flex;
    align-items: center;
    gap: 8px;
    height: 32px;
    padding: 0 10px;
    font-size: var(--fs-md);
    text-align: left;
    color: var(--fg-2);
  }
  .r:hover {
    background: var(--bg-3);
  }
  .r.on {
    color: var(--fg-1);
    background: var(--bg-3);
  }
  .dot {
    width: 11px;
    height: 11px;
    border-radius: 50%;
    box-shadow: inset 0 0 0 1px var(--fg-4);
  }
  .on .dot {
    background: var(--mint);
    box-shadow:
      inset 0 0 0 3px var(--bg-2),
      0 0 0 1px var(--mint);
  }
  footer {
    flex: none;
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 6px;
    padding: 10px 12px;
    border-top: 1px solid var(--line);
    background: var(--bg-1);
  }
  .err {
    flex: 1 0 100%;
    margin: 0 0 2px;
    font-size: var(--fs-sm);
    color: var(--red-fg);
  }
  .sp {
    flex: 1;
  }
  .ghost {
    font-size: var(--fs-base);
    color: var(--fg-3);
    padding: 5px 8px;
  }
  .ghost:hover {
    color: var(--fg-1);
  }
  .primary {
    height: 30px;
    padding: 0 12px;
    font-size: var(--fs-md);
    font-weight: var(--fw-bold);
    white-space: nowrap;
    color: var(--mint-ink);
    background: var(--mint);
  }
  .primary:hover:not(:disabled) {
    background: var(--mint-hi);
  }
  .primary:disabled {
    color: var(--fg-4);
    background: var(--bg-3);
    cursor: default;
  }
</style>
