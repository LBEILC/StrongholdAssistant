// 只实现上游 loadChessData 读取固定表时用到的接口。无文件访问，缺省表保持未加载。
import tables from './tables.json'

const entries = new Map(Object.entries(tables).map(([key, value]) => ['data/' + key, value]))
entries.set('data/char-names.zh_CN.json', Object.fromEntries(tables.charIds.map(id => [id, id])))

export const enemyTypes = new Set(tables.enemyTypes)
export const bossIds = tables.bossIds
export const join = (...parts) => parts.filter(part => part && part !== '.').join('/')
export const resolve = join
export const existsSync = name => entries.has(name)
export const readFileSync = name => JSON.stringify(entries.get(name))
