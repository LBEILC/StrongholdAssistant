<script module lang="ts">
  import { app } from '../lib/state.svelte'
  import { charMap, itemMap } from '../lib/skland'
  import type { ReplayOperator, ReplayPiece } from '../lib/api'

  const operators = charMap(app.catalog)
  const items = itemMap(app.catalog)
  // 同一枚棋子可能属于不同自选干员。没有实际干员 ID 时只保留阶数、精锐等实报信息。
  export function replayName(piece: ReplayOperator | ReplayPiece) {
    return 'charId' in piece ? piece.charId && operators.get(piece.charId)?.name : items.get(piece.chessId)
  }
</script>

<script lang="ts">
  import { asset, ROMAN } from '../lib/assets'
  import TierBadge from './TierBadge.svelte'

  let { piece, label = '', compact = false }: {
    piece: ReplayOperator | ReplayPiece
    label?: string
    compact?: boolean
  } = $props()
  const name = $derived(replayName(piece))
  const unit = $derived('charId' in piece)
  const tier = $derived('tier' in piece ? piece.tier : name ? app.eq(name).tier : null)
  const title = $derived([label, name || (unit ? '未知干员' : '未知装备'), tier && ROMAN[tier] + ' 阶',
    piece.elite && (unit ? '精锐' : '进阶')].filter(Boolean).join(' · '))
</script>

<span class="piece" class:item={!unit} class:unknown={!name} style:--color={tier ? `var(--tier-${tier})` : 'var(--line)'} {title} role="img" aria-label={title}>
  {#if name}
    <img class="pic" src={unit ? asset.operator(name) : asset.equipment(name)} alt="" draggable="false" />
  {:else}
    <b>?</b>
  {/if}
  {#if tier && !compact}<span class="tier"><TierBadge {tier} size={12} /></span>{/if}
  {#if piece.elite}<img class="elite" src={asset.card('icon_golden')} alt="" draggable="false" />{/if}
</span>

<style>
  .piece {
    display: grid;
    place-items: center;
    position: relative;
    width: var(--piece, 28px);
    aspect-ratio: 1;
    background: var(--bg-3);
    border-bottom: 2px solid var(--color);
    color: var(--fg-2);
    user-select: none;
  }
  .pic { position: absolute; width: 100%; height: 100%; object-fit: cover; }
  .item .pic { width: 86%; height: 86%; object-fit: contain; }
  .unknown { background: var(--bg-3) var(--hatch); }
  .tier { position: absolute; top: 0; left: 0; display: flex; }
  .elite {
    position: absolute;
    bottom: 0;
    left: 0;
    width: 46%;
    aspect-ratio: 40 / 27;
    object-view-box: inset(0px 16px 0px 4px);
    filter: drop-shadow(0 1px 1px #000);
  }
</style>
