export interface DamageRound {
  number: number
  seats: (number | null)[]
  operators: { name: string; seat: number; damage: number }[]
  dealt: number | null
  hp: number | null
  inferred: boolean
  settled: boolean
  ended: boolean
}
export interface DamageState {
  status: string
  running: boolean
  current?: number
  match?: number
  partial?: boolean
  rounds: DamageRound[]
}
export function share(value: number | null, sum: number) {
  return value == null || sum <= 0 ? '—' : ((value * 100) / sum).toFixed(1) + '%'
}
export function totals(row: DamageRound) {
  const seats = row.seats.filter((v): v is number => v != null)
  const sum = seats.reduce((a, b) => a + b, 0)
  return { sum, count: seats.length }
}
