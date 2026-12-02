<script lang="ts">
  import { fly, fade } from 'svelte/transition'
  import { cubicOut } from 'svelte/easing'
  import { app } from '../lib/state.svelte'
  import { asset } from '../lib/assets'
  import { CATALOGS, markGameVersionSeen, opChanges, summary } from '../lib/game-versions'

  // 换了游戏版本后第一次打开（434）：这一版卫戍协议改了什么。软件的「这一版有什么新东西」在时排在它后面；关掉就记为看过
  const v = $derived(app.whatsNew ? null : app.gameNews)
  const c = $derived(v?.changes)
  /** 名字太多时只列前几个 */
  const few = (list: string[], n = 6) => list.slice(0, n).join('、') + (list.length > n ? ` 等 ${list.length} 个` : '')
  const lines = $derived.by(() => {
    if (!c) return []
    const ops = opChanges(c).map((o) => o.name)
    return [
      { label: '干员改动', names: ops },
      { label: '盟约', names: c.covenants.map((k) => k.name) },
      ...CATALOGS.map((x) => ({ label: x.label, names: [...c[x.key].added, ...c[x.key].removed, ...c[x.key].changed.map((i) => i.name)]})),
    ].filter((x) => x.names.length)
  })
  const done = () => {
    markGameVersionSeen()
    app.gameNews = null
  }
  const openAll = () => {
    done()
    app.setTab('codex')
    app.codexVersion = true
  }
</script>

<svelte:window onkeydown={(e) => v && e.key === 'Escape' && done()} />

{#if v && c}
  <div class="scrim" transition:fade={{ duration: 200 }}></div>
  <div class="wrap">
    <div class="card" role="dialog" aria-label="游戏版本改动" in:fly={{ y: 24, duration: 280, easing: cubicOut }} out:fade={{ duration: 150 }}>
      <header>
        <span class="term tag">Game Update</span>
        <h3>卫戍协议数据更新到 <b class="term">{v.client}</b></h3>
        <p>{v.date} · {summary(c).map((s) => `${s.label} ${s.n}`).join(' · ')}</p>
      </header>
      <div class="body">
        {#each [['进池', c.added], ['出池', c.removed]] as [label, names] (label)}
          {#if names.length}
            <div class="row">
              <em class="lbl" class:in={label === '进池'}>{label}</em>
              <div class="ops">
                {#each names as n (n)}
                  <span class="op" class:gone={label === '出池'}><img src={asset.operator(n)} alt="" /><span>{n}</span></span>
                {/each}
              </div>
            </div>
          {/if}
        {/each}
        <dl>
          {#each lines as l (l.label)}
            <dt>{l.label}</dt>
            <dd>{few(l.names)}</dd>
          {/each}
        </dl>
      </div>
      <footer>
        <button class="ghost" onclick={openAll}>查看全部改动</button>
        <button class="primary" onclick={done}>知道了</button>
      </footer>
    </div>
  </div>
{/if}

<style>
  .scrim {
    position: fixed;
    inset: 0;
    z-index: 70;
    background: var(--scrim-strong);
  }
  .wrap {
    position: fixed;
    inset: 0;
    z-index: 71;
    display: grid;
    place-items: center;
    grid-template-rows: minmax(0, 1fr);
    padding: 16px 12px;
  }
  .card {
    position: relative;
    width: 100%;
    max-height: 100%;
    display: flex;
    flex-direction: column;
    background:
      var(--noise),
      linear-gradient(180deg, var(--sheet-top), var(--sheet-bottom) 160px);
    box-shadow:
      inset 0 0 0 1px var(--line-strong),
      0 16px 40px rgb(var(--shade-rgb) / 0.6);
  }
  .card::before {
    content: '';
    position: absolute;
    top: 0;
    left: 12px;
    width: 64px;
    height: 2px;
    background: var(--gold);
  }
  header {
    padding: 14px 14px 8px;
  }
  .tag {
    font-size: var(--fs-2xs);
    padding: 2px 5px 1px;
    color: var(--gold-ink);
    background: var(--gold);
  }
  h3 {
    margin: 8px 0 2px;
    font-size: var(--fs-2xl);
  }
  h3 b {
    color: var(--gold);
  }
  header p {
    margin: 0;
    font-size: var(--fs-sm);
    color: var(--fg-3);
  }
  .body {
    flex: 1;
    min-height: 0;
    overflow-y: auto;
    padding: 4px 14px 10px;
  }
  .row {
    display: flex;
    align-items: flex-start;
    gap: 8px;
    margin-bottom: 8px;
  }
  .lbl {
    flex: none;
    margin-top: 2px;
    font-style: normal;
    font-size: var(--fs-2xs);
    font-weight: var(--fw-bold);
    padding: 1px 5px;
    color: var(--fg-3);
    box-shadow: inset 0 0 0 1px var(--line);
  }
  .lbl.in {
    color: var(--mint-ink);
    background: var(--mint);
    box-shadow: none;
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
  .op.gone img {
    filter: grayscale(1);
    opacity: 0.55;
  }
  .op.gone span {
    color: var(--fg-4);
    text-decoration: line-through;
  }
  dl {
    display: grid;
    grid-template-columns: auto 1fr;
    gap: 4px 10px;
    margin: 4px 0 0;
    font-size: var(--fs-base);
    line-height: 1.5;
  }
  dt {
    color: var(--fg-4);
    font-size: var(--fs-sm);
    padding-top: 1px;
  }
  dd {
    margin: 0;
    color: var(--fg-2);
  }
  footer {
    display: flex;
    justify-content: flex-end;
    gap: 6px;
    padding: 10px 14px;
    border-top: 1px solid var(--line);
    background: var(--bg-1);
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
    padding: 0 18px;
    font-size: var(--fs-md);
    font-weight: var(--fw-bold);
    color: var(--mint-ink);
    background: var(--mint);
  }
  .primary:hover {
    background: var(--mint-hi);
  }
</style>
