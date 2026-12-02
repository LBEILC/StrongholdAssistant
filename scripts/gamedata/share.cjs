// 用产品编解码器记录上一版目录，并验证旧序号在宿主、广场和预览中仍指向同一条目。
const fs = require('node:fs');
const path = require('node:path');
const ts = require('../../src/ui/node_modules/typescript');
const { updateVersions } = require('./share-versions.cjs');
const [oldPath, plazaPath, hostPath, mockPath, historyPath, versionsPath, oldDir, newDir, client, season, date] = process.argv.slice(2);
const read = p => JSON.parse(fs.readFileSync(p, 'utf8'));
const old = read(oldPath), current = read(plazaPath), history = read(historyPath);
const source = path.resolve(__dirname, '../../src/ui/src/lib/share.ts');
const js = ts.transpileModule(fs.readFileSync(source, 'utf8'), {
  compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022, esModuleInterop: true },
}).outputText;
const codec = {};
new Function('exports', 'require', js)(codec, name => {
  if (name !== './share-history.json') throw Error(name);
  return history;
});
const prev = codec.fingerprint(old), next = codec.fingerprint(current);
const hex = prev.toString(16).padStart(4, '0');
const currentHex = next.toString(16).padStart(4, '0');
updateVersions(versionsPath, currentHex, client, season, oldDir, newDir, date);
if (!read(versionsPath).versions.at(-1).fingerprints.includes(currentHex))
  throw Error('当前目录指纹不在最新游戏版本记录中：' + currentHex);
if (prev !== next && !history[hex]) {
  history[hex] = {
    covenants: old.covenants.map(c => c.id), operators: old.operators.map(o => o.name),
    equipment: old.equipment.map(e => e.name), strategies: old.strategies.map(s => s.id),
    operatorConfigs: Object.fromEntries(old.operators.map(o => [o.name, { skills: o.skills, modules: o.modules }])),
  };
  fs.writeFileSync(historyPath, JSON.stringify(history, null, 2) + '\n');
}
const catalogs = [current, read(hostPath), read(mockPath)];
for (const catalog of catalogs) {
  if (catalog.operators.length > 256 || catalog.equipment.length > 256 ||
      catalog.strategies.length > 255 || catalog.covenants.length > 128) throw Error('目录超出分享码序号范围');
  if (codec.fingerprint(catalog) !== next) throw Error('目录指纹不一致');
  for (const [kind, key] of Object.entries({ operators: 'name', equipment: 'name', covenants: 'id', strategies: 'id' }))
    if (!old[kind].every((v, i) => catalog[kind][i]?.[key] === v[key]))
      throw Error('历史序号变化：' + kind);
}
let count = 0;
for (const op of old.operators) {
  const member = { name: op.name, key: true };
  const basic = { name: '目录兼容', members: [member], equipment: [], goals: [], strategyId: null };
  const equipped = { ...member, equipment: [{ name: old.equipment[0].name, priority: true }] };
  for (const lineup of [basic, { ...basic, members: [equipped] },
    { ...basic, members: [{ ...member, elite: true, skill: op.skills?.[0]?.id, module: op.modules?.[0]?.id }] },
    { ...basic, upgrades: [{ round: 1, level: 2 }] }]) {
    const code = codec.encodeLineup(lineup, old);
    const expected = codec.decodeLineup(code, old);
    if (!expected.ok) throw Error('原目录无法解码 ' + code);
    for (const catalog of catalogs) {
      const decoded = codec.decodeLineup(code, catalog);
      if (!decoded.ok || JSON.stringify({ ...decoded.lineup, updatedAt: null }) !== JSON.stringify({ ...expected.lineup, updatedAt: null }))
        throw Error('旧码导入失败：' + op.name + ' ' + code);
    }
    count++;
  }
}
console.log('SA1～SA4 ' + count + ' 条旧码通过三个目录，指纹 ' + hex + ' → ' + next.toString(16));
