// 仅更新内置数据时运行。来源与逐文件 SHA-256 见 upstream.json，游戏数据归上海鹰角网络所有。
import { createHash } from 'node:crypto'
import { readFileSync, writeFileSync } from 'node:fs'
import { resolve } from 'node:path'
import upstream from '../upstream.json' with { type: 'json' }
import enemies from '../../../data/enemies.json' with { type: 'json' }
import routes from '../../../data/garrison_routes.json' with { type: 'json' }

function read(name) {
  const bytes = readFileSync(resolve(process.argv[2], name.replaceAll('/', '_')))
  if (createHash('sha256').update(bytes).digest('hex') !== upstream.files[name]) throw Error('校验失败 ' + name)
  return JSON.parse(bytes)
}

function keep(rows, columns) {
  return Object.fromEntries(Object.entries(rows).map(([key, row]) =>
    [key, Object.fromEntries(columns.map(col => [col, row[col]]))]))
}

const manifest = read('data/versions.json')
const names = read('data/enemy-names.zh_CN.json')
const tables = {
  bossIds: routes.bossIds,
  enemyTypes: Object.keys(read('data/enemy-pool.json').types),
  charIds: Object.keys(read('data/char-names.zh_CN.json')),
  'versions.json': { latest: manifest.latest, versions: manifest.versions.map(({ version, dir }) => ({ version, dir })) },
  'enemy-names.zh_CN.json': Object.fromEntries(enemies.map(({ id, name }) => {
    if (names[id]?.trim() !== name) throw Error('与宿主敌人表不一致 ' + id)
    return [id, name]
  })),
}
for (const { dir } of manifest.versions) {
  const prefix = dir === '.' ? '' : dir + '/'
  const chess = prefix + 'chess-id-map.zh_CN.json'
  const bonds = prefix + 'covenants.zh_CN.json'
  const skills = prefix + 'skill-info.zh_CN.json'
  tables[chess] = { chess: keep(read('data/' + chess).chess,
    ['kind', 'identifier', 'name', 'charId', 'backupCharId', 'upgradeChessId', 'chessLevel', 'bondIds']) }
  tables[bonds] = keep(read('data/' + bonds), ['identifier', 'name', 'tiers', 'stack', 'mode', 'bench'])
  tables[skills] = keep(read('data/' + skills), ['bid'])
}
writeFileSync(new URL('./tables.json', import.meta.url), JSON.stringify(tables, null, 2) + '\n')
