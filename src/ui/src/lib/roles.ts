// 干员定位标签（SA-28，v1.4.0）：给新手的粗分类，数据见 Operator.roles（443 规则生成 + 人工核对）
import type { OperatorRole } from './api'

export const ROLES: { id: OperatorRole; label: string; tip: string }[] = [
  { id: 'stack', label: '叠层', tip: '让盟约或自己的层数增加：产层、转换、放大上限、给队友加层' },
  { id: 'damage', label: '输出', tip: '主要靠自己打伤害' },
  { id: 'tank', label: '承伤', tip: '站前排阻挡、扛伤害' },
  { id: 'support', label: '辅助', tip: '治疗、控制、削弱敌人或强化队友' },
  { id: 'economy', label: '经济', tip: '产资金、产装备、强化装备、改价格或额外获得干员' },
]
export const roleLabel = (id: OperatorRole) => ROLES.find((r) => r.id === id)!.label
