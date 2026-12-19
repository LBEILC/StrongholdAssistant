<script lang="ts">
  import { onMount } from 'svelte'
  import { api } from '../lib/api'
  import { app } from '../lib/state.svelte'
  import { asset } from '../lib/assets'
  import { share, totals, type DamageState } from '../lib/damage'
  let value = $state<DamageState>({ status: 'unavailable', running: false, rounds: [] })
  let busy = $state(false)
  let folded = $state(false)
  let round = $state(0)
  let seat = $state(0)
  let seq = 0
  let polling = false
  const row = $derived(value.rounds.find((x) => x.number === round) ?? value.rounds.at(-1))
  const summary = $derived(row && totals(row))
  const selected = $derived(row?.operators.filter((x) => !seat || seat === x.seat) ?? [])
  const denom = $derived(selected.reduce((a, b) => a + b.damage, 0))
  const names = new Set(app.catalog.operators.map((o) => o.name))
  const label: Record<string, string> = {
    off: '未开启',
    starting: '启动中',
    waiting: '等待 PC 游戏',
    multiple: '检测到多个游戏，请只保留一个',
    lobby: '等待对局连接',
    sync: '等待同步',
    battle: '等待首领伤害',
    live: '实战同步',
    previous: '连接已结束 · 上次记录',
    missing: '缺少统计组件',
    elevated: '请用普通权限启动助手后再开启',
    driver: 'Npcap 无法使用，请检查安装和权限',
    failed: '统计组件已停止，请重新开启',
    incompatible: '同步数据无法解析，已停止',
    test: '模拟数据 · 离线测试',
    error: '无法读取状态，请停止或退出助手',
  }
  async function request(action: 'start' | 'stop' | 'read') {
    if (action === 'read' && (busy || polling)) return
    if (action !== 'read') busy = true
    else polling = true
    const id = ++seq
    try {
      const next = await api.localDamage(action)
      if (id !== seq) return
      if (next.match !== value.match || next.rounds.length !== value.rounds.length) {
        round = 0
        seat = 0
      }
      value = next
      if (action === 'start') folded = false
    } catch {
      if (id === seq && value.status !== 'unavailable') value = { status: 'error', rounds: [], running: true }
    } finally {
      if (action === 'read') polling = false
      else busy = false
    }
  }
  onMount(() => {
    void request('read')
  })
  $effect(() => {
    if (!value.running) return
    const timer = setInterval(() => void request('read'), 750)
    return () => clearInterval(timer)
  })
  const fmt = (n: number | null) => (n == null ? '—' : n.toLocaleString('zh-CN'))
</script>

{#if value.status !== 'unavailable'}
  <div class="damage-box" class:live={value.running} class:test={value.status === 'test'}>
    <div class="bar">
      <button class="head" onclick={() => (folded = !folded)} aria-expanded={!folded}><i></i>实战伤害</button>
      <span class="status">{label[value.status] ?? '暂无数据'}{value.current ? ' · R' + value.current : ''}</span>
      {#if row}<button onclick={() => (folded = !folded)}>{folded ? '展开' : '收起'}</button>{/if}
      <button class="action" disabled={busy} onclick={() => request(value.running ? 'stop' : 'start')}
        >{value.running ? '停止' : '开启'}</button
      >
    </div>
    {#if !folded}
      {#if row && summary}
        <div class="bar filter">
          {#each value.rounds as r (r.number)}
            <button
              class:on={row.number === r.number}
              onclick={() => {
                round = r.number
                seat = 0
              }}>R{r.number} 首领</button
            >
          {/each}
          <span>{row.settled ? '含结算数据' : row.ended ? '已结束' : '同步记录'}{row.inferred ? ' · 回合推断' : ''}</span>
        </div>
        {#if value.partial}<p class="warn">中途接入或同步有缺口，仅显示已收到的记录。</p>{/if}
        <div class="sum">
          <div>
            首领已损生命<b>{fmt(row.dealt)}</b>{#if row.hp}<small>总生命 {fmt(row.hp)}</small>{/if}
          </div>
          <div>已报 {summary.count} 席合计<b>{summary.count ? fmt(summary.sum) : '—'}</b></div>
        </div>
        <p>各席占已报合计 · 点席位筛选干员</p>
        {#each row.seats as amount, i}
          <button class="line" class:on={seat === i + 1} onclick={() => (seat = seat === i + 1 ? 0 : i + 1)}>
            <span>{i + 1} 席</span>
            <span class="track"><i style:width={(summary.sum && amount ? (amount * 100) / summary.sum : 0) + '%'}></i></span>
            <b>{fmt(amount)}</b><em>{share(amount, summary.sum)}</em>
          </button>
        {/each}
        <div class="bar sub">
          <strong>{seat ? seat + ' 席' : '全部'} · 干员对首领伤害</strong>
          {#if seat}<button onclick={() => (seat = 0)}>全部席位</button>{/if}
        </div>
        <div class="oplist">
          {#each selected as op}
            <div class="line op">
              <span class="name">
                <small>{op.seat}席</small>
                {#if names.has(op.name)}<img src={asset.operator(op.name)} alt="" />{/if}{op.name}
              </span>
              <b>{fmt(op.damage)}</b><em>{share(op.damage, denom)}</em>
              <i style:width={(denom ? (op.damage * 100) / denom : 0) + '%'}></i>
            </div>
          {:else}
            <p>暂无该范围的干员明细。</p>
          {/each}
        </div>
        <p>干员占比按当前明细合计。同步可能只含部分干员，未报显示 —，不与席位合计相加。</p>
      {:else if value.running}
        <p>只统计本机 PC 首领战。切页后继续，停止即清空。普通波次无同步伤害明细。</p>
      {:else if value.status === 'off'}
        <p>仅本机 PC 首领战 · 按需开启 Npcap 只读统计</p>
      {/if}
    {/if}
  </div>
{/if}

<style>
  .damage-box {
    break-inside: avoid;
    max-height: 52vh;
    overflow: auto;
    min-width: 0;
    flex: none;
    background: var(--bg-2);
    padding: 9px 10px;
    border-radius: 5px;
    border: 1px solid var(--line);
    color: var(--fg-2);
    font-size: var(--fs-xs);
    font-variant-numeric: tabular-nums;
  }
  .bar,
  .head,
  .name {
    display: flex;
    align-items: center;
    gap: 6px;
  }
  .bar {
    flex-wrap: wrap;
  }
  .damage-box > .bar:first-child {
    position: sticky;
    top: -9px;
    background: var(--bg-2);
    z-index: 1;
    padding: 4px 0;
  }
  button {
    color: var(--mint);
    font-size: var(--fs-xs);
  }
  .head,
  strong {
    color: var(--fg-1);
    font-size: var(--fs-sm);
    font-weight: var(--fw-bold);
  }
  .head i {
    height: 7px;
    width: 7px;
    border-radius: 50%;
    background: var(--fg-4);
  }
  .live .head i {
    background: var(--mint);
    box-shadow: var(--mint-glow);
  }
  .status {
    color: var(--fg-3);
    margin-right: auto;
  }
  .live .status {
    color: var(--mint);
  }
  .test .status,
  .warn {
    color: var(--gold);
  }
  .action,
  .filter button {
    border: 1px solid var(--mint-lo);
    padding: 3px 9px;
    border-radius: 4px;
    background: var(--mint-tint);
  }
  .filter {
    margin-top: 8px;
  }
  .filter button:not(.on) {
    background: transparent;
    border-color: var(--line);
    color: var(--fg-3);
  }
  p {
    margin: 5px 0 0;
    line-height: 1.55;
    color: var(--fg-3);
  }
  .sum {
    display: grid;
    grid-template-columns: 1fr 1fr;
    gap: 4px;
    margin-top: 8px;
  }
  .sum div {
    padding: 7px;
    background: var(--bg-1);
    border-radius: 4px;
  }
  .sum b {
    display: block;
    font-size: var(--fs-base);
    color: var(--fg-1);
    margin-top: 3px;
  }
  .line {
    display: grid;
    grid-template-columns: 32px 1fr 83px 49px;
    align-items: center;
    gap: 4px;
    text-align: left;
    width: 100%;
    font-size: var(--fs-xs);
    color: var(--fg-2);
    padding: 6px 4px;
    position: relative;
  }
  .line.on,
  .line:hover {
    background: var(--mint-tint);
  }
  .track,
  .track i {
    height: 5px;
    border-radius: 2px;
    background: var(--line);
    display: block;
  }
  .track i,
  .op > i {
    background: var(--mint);
  }
  b,
  em {
    text-align: right;
    font-style: normal;
  }
  em,
  small {
    color: var(--fg-3);
  }
  .sub {
    border-top: 1px solid var(--line);
    margin-top: 4px;
    padding-top: 8px;
    justify-content: space-between;
  }
  .oplist {
    min-width: 0;
  }
  .op {
    grid-template-columns: 1fr 78px 44px;
  }
  .op > i {
    height: 2px;
    position: absolute;
    bottom: 0;
    opacity: 0.65;
  }
  img {
    width: 24px;
    height: 24px;
    object-fit: cover;
    border-radius: 4px;
  }
  .name {
    min-width: 0;
    overflow-wrap: anywhere;
  }
</style>
