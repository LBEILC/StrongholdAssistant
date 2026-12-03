<script lang="ts">
  import { app } from '../lib/state.svelte'
  import { tips, KIND_LABEL, isStale, type Tip } from '../lib/tips.svelte'
  import Icon from './Icon.svelte'

  // 本局首领卡下面的一条避坑（436）：我的错题本优先，再取广场上最有用的；可能已过时的不露。
  // 点开是首领详情，Tips 在详情最后。没有就不占地方
  let { bossId }: { bossId: string } = $props()
  let remote = $state<Tip[]>([])
  $effect(() => {
    const id = bossId
    remote = []
    tips.list({ target: { kind: 'boss', id }, limit: 3 }).then((r) => id === bossId && (remote = r.tips), () => {})
  })
  const top = $derived(tips.merge(tips.localFor({ kind: 'boss', id: bossId }), remote).find((v) => !isStale(v)))
</script>

{#if top}
  <button class="bt k-{top.kind}" onclick={() => (app.detail = { kind: 'boss', id: bossId })} title="看这个首领的全部 Tips">
    <span class="kd"><Icon name="bulb" size={12} />{KIND_LABEL[top.kind]}</span>
    <span class="tx">{top.text}</span>
    <span class="by">{top.local ? '我的错题本' : top.remote!.author.nickname}</span>
  </button>
{/if}

<style>
  .bt {
    --kc: var(--red-fg);
    --kc-rgb: var(--red-fg-rgb);
    display: grid;
    grid-template-columns: auto 1fr;
    gap: 2px 8px;
    margin-top: -2px;
    padding: 6px 8px;
    text-align: left;
    background: rgb(var(--kc-rgb) / 0.07);
    box-shadow: inset 0 0 0 1px rgb(var(--kc-rgb) / 0.28);
  }
  .k-trick {
    --kc: var(--mint);
    --kc-rgb: var(--mint-rgb);
  }
  .bt:hover {
    background: rgb(var(--kc-rgb) / 0.12);
  }
  .kd {
    display: inline-flex;
    align-items: center;
    gap: 3px;
    font-size: var(--fs-sm);
    font-weight: var(--fw-bold);
    line-height: 1.55;
    color: var(--kc);
    white-space: nowrap;
  }
  .tx {
    font-size: var(--fs-sm);
    line-height: 1.55;
    color: var(--fg-1);
    display: -webkit-box;
    -webkit-line-clamp: 2;
    line-clamp: 2;
    -webkit-box-orient: vertical;
    overflow: hidden;
  }
  .by {
    grid-column: 2;
    font-size: var(--fs-xs);
    color: var(--fg-4);
  }
</style>
