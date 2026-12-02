// 按产品目录里的名字比较实际效果，避免把上游棋子重新编号记为玩法变化。
const fs = require('node:fs');
const path = require('node:path');
const { isDeepStrictEqual } = require('node:util');

function readData(dir, file) {
  return JSON.parse(fs.readFileSync(path.join(dir, file), 'utf8'));
}

function traits(state) {
  return state.traits.map(t => t.traitDescription.replace(
    /[(（]已[^()（）]*\{showtag_value_\d+\}[^()（）]*[)）]/gu, ''
  )).join('；');
}

const damageNames = { PHYSIC: '物理', MAGIC: '法术', HEAL: '治疗', NO_DAMAGE: '无' };
const catalogKey = { equipment: 'name', strategies: 'id', bosses: 'enemyId', enemies: 'id' };
const catalogFields = {
  equipment: [
    ['档位', x => x.tier],
    ['效果', x => x.normal?.effectDescription],
    ['精锐效果', x => x.elite?.effectDescription],
  ],
  strategies: [
    ['效果', x => x.description], ['初始生命', x => x.initialHp], ['解锁条件', x => x.unlockRequirement],
  ],
  bosses: [
    ['伤害类型', x => x.damageTypes?.map(t => damageNames[t] ?? t), '、'],
    ['能力', x => x.abilityList],
  ],
  enemies: [
    ['生命值', x => x.hp], ['攻击力', x => x.atk], ['防御力', x => x.def], ['法术抗性', x => x.res],
    ['攻击间隔', x => x.attackTime], ['移动速度', x => x.speed], ['重量', x => x.weight], ['能力', x => x.abilities],
  ],
};

function fieldChanges(kind, old, current) {
  const fields = [];
  const clean = value => String(value).replace(/\r\n?/g, '\n').trim();
  const text = (value, separator) => (Array.isArray(value) ? value.map(clean).join(separator) : clean(value)) || '无';
  for (const [label, get, separator = '\n'] of catalogFields[kind]) {
    const before = get(old), after = get(current);
    if (before == null || after == null) continue;
    if (Array.isArray(before) && Array.isArray(after) &&
        isDeepStrictEqual(before.map(clean).sort(), after.map(clean).sort())) continue;
    const from = text(before, separator), to = text(after, separator);
    if (from !== to) fields.push({ label, from, to });
  }
  return fields;
}

function catalogChanges(kind, oldDir, newDir) {
  function byId(dir) {
    const data = readData(dir, kind + '.json');
    const rows = kind === 'enemies' ? data : data[kind];
    return new Map(rows.map(row => [row[catalogKey[kind]], row]));
  }
  const old = byId(oldDir), current = byId(newDir);
  // 两版合看，同名的新增、移除和保留变体都带编号。
  const enemyIds = new Map();
  if (kind === 'enemies') {
    for (const [id, row] of [...old, ...current]) {
      if (!enemyIds.has(row.name)) enemyIds.set(row.name, new Set());
      enemyIds.get(row.name).add(id);
    }
  }
  const nameOf = row => enemyIds.get(row.name)?.size > 1
    ? `${row.name}（${row.id.replace(/^enemy_/, '')}）` : row.name;
  const added = [], changed = [];
  const removed = [...old].filter(([id]) => !current.has(id)).map(([, row]) => row);
  for (const [id, row] of current) {
    if (!old.has(id)) {
      // 同名且玩法字段相同的一进一出是换编号；单纯新增的同名变体仍要记录。
      const renumbered = removed.findIndex(prev => prev.name === row.name && !fieldChanges(kind, prev, row).length);
      if (renumbered >= 0) removed.splice(renumbered, 1);
      else added.push(nameOf(row));
      continue;
    }
    const fields = fieldChanges(kind, old.get(id), row);
    if (fields.length) changed.push({ name: nameOf(row), fields });
  }
  return { added, removed: removed.map(nameOf), changed };
}

function versionChanges(oldDir, newDir) {
  const old = readData(oldDir, 'operators.json').operators;
  const current = readData(newDir, 'operators.json').operators;
  const pool = ops => new Set(ops.filter(o => o.inShopPool !== false && !o.diy).map(o => o.name));
  const oldPool = pool(old), newPool = pool(current);
  const added = [...newPool].filter(name => !oldPool.has(name));
  const removed = [...oldPool].filter(name => !newPool.has(name));
  const oldOperators = new Map(old.map(o => [o.name, o]));
  const effect = [], covenant = [], tier = [];
  for (const op of current) {
    const prev = oldOperators.get(op.name);
    if (!prev) continue;
    if (prev.tier !== op.tier) tier.push({ name: op.name, from: prev.tier, to: op.tier });
    const from = traits(prev.normal), to = traits(op.normal);
    if (from !== to || traits(prev.elite) !== traits(op.elite))
      effect.push({ name: op.name, from, to });
    const before = [...prev.coreCovenants, ...prev.additionalCovenants];
    const after = [...op.coreCovenants, ...op.additionalCovenants];
    if (!isDeepStrictEqual(before, after)) covenant.push({ name: op.name, from: before, to: after });
  }
  const oldEffects = readData(oldDir, 'covenant_effects.json').covenants;
  const newEffects = readData(newDir, 'covenant_effects.json').covenants;
  const ids = readData(newDir, 'covenant_ids.json');
  // 逐档条件和说明相同，只调整了表内排列时不算改动。
  const tierTexts = tiers => tiers.map(({ condition, text }) => JSON.stringify([condition, text])).sort();
  const covenants = Object.entries(newEffects)
    .filter(([name, value]) => Object.hasOwn(oldEffects, name) && !isDeepStrictEqual(tierTexts(oldEffects[name]), tierTexts(value)))
    .map(([name, to]) => ({ id: ids[name], name, from: oldEffects[name], to }));
  const catalogs = Object.fromEntries(Object.keys(catalogFields)
    .map(kind => [kind, catalogChanges(kind, oldDir, newDir)]));
  return { added, removed, effect, covenant, covenants, tier, ...catalogs };
}

function updateVersions(file, fingerprint, client, season, oldDir, newDir, date) {
  const log = JSON.parse(fs.readFileSync(file, 'utf8'));
  const last = log.versions.at(-1);
  // 没有 client.txt 的临时表按当前客户端演练，输出只写入演练目录。
  if (!client || client === last.client) {
    if (last.fingerprints.includes(fingerprint)) return;
    last.fingerprints.push(fingerprint);
  } else {
    if (last.fingerprints.includes(fingerprint))
      console.log(`客户端从 ${last.client} 变为 ${client}，共享指纹 ${fingerprint}，阵容码分不出这两个版本，按新版本处理。`);
    const changes = versionChanges(oldDir, newDir);
    log.versions.push({ client, season, date, fingerprints: [fingerprint], changes });
  }
  fs.writeFileSync(file, JSON.stringify(log, null, 2) + '\n');
}

module.exports = { updateVersions };
