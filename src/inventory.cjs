'use strict';

const { K, readInventories, column, at, exact } = require('./vendor-story/vendor/checker/inventory-model.cjs');
const { joaat } = require('./vendor-story/vendor/workshop/hash.cjs');
const { actorInventory, readStats } = require('./wallet.cjs');

const cigarettes = joaat('consumable_pocket_cigarettes_001');
const zombix = joaat('consumable_pocket_pills_001');
const limits = new Map([[cigarettes, 40], [zombix, 5]]);
const pocket = joaat('slotid_pocket');
const characterList = '$0x1085013f';
const itemNames = new Map([
  [cigarettes, '香烟'], [zombix, 'Zombix'],
  [joaat('consumable_pocket_cigars_001'), 'Macizo 雪茄'], [joaat('currency_cash'), '现金'],
  [joaat('consumable_drink_water_bottle_001'), 'Rainé 瓶装水'],
]);
const hex = value => '0x' + (value >>> 0).toString(16).padStart(8, '0');

function exactColumn(doc, path) {
  const c = column(at(doc.root, path), path);
  return c.values.map((value, i) => exact(doc, [...c.path, i], value));
}

function characterGuid(doc, bag, actorIndex) {
  const path = [...bag.inventoryPath, characterList];
  const chars = at(doc.root, bag.inventoryPath)[characterList];
  if (!chars) return null;
  const ids = exactColumn(doc, [...path, K.guid]);
  const items = column(chars[K.item], [...path, K.item]).values;
  const slots = column(chars[K.slot], [...path, K.slot]).values;
  if (ids.length !== items.length || slots.length !== items.length) return null;
  const matches = ids.filter((_, i) => items[i] === joaat('character') &&
    slots[i] === joaat('slotid_character_' + actorIndex));
  return matches.length === 1 ? matches[0] : null;
}

function inspectInventory(doc) {
  const inventories = readInventories(doc), stacks = [], editable = [];
  for (const actor of ['jason', 'lucia']) {
    const bag = actorInventory(inventories, actor);
    const p = bag.inventoryPath, main = at(doc.root, [...p, K.main]);
    const ids = exactColumn(doc, [...p, K.main, K.guid]);
    const parents = exactColumn(doc, [...p, K.parents]);
    const indices = column(main[K.parent], [...p, K.main, K.parent]).values;
    const owner = characterGuid(doc, bag, p[5]);
    const counts = new Map();
    for (const row of bag.rows) {
      if (limits.has(row.itemHash)) counts.set(row.itemHash, (counts.get(row.itemHash) || 0) + 1);
    }
    for (const row of bag.rows) {
      if (!row.registered) continue;
      const stack = { actor, item: hex(row.itemHash), name: itemNames.get(row.itemHash) || '',
        slot: hex(row.slotHash), guid: ids[row.row], parent: parents[indices[row.row]], quantity: row.quantity };
      stacks.push(stack);
      const max = limits.get(row.itemHash);
      if (counts.get(row.itemHash) === 1 && row.slotHash === pocket && !row.equipped &&
          stack.parent === owner && row.quantity >= 1 && row.quantity <= max) {
        editable.push({ ...stack, min: 1, max, quantityPath: row.quantityPath });
      }
    }
  }
  return { stacks, editable };
}

function stackKey(row) {
  return JSON.stringify([row.actor, row.guid, row.parent, row.item, row.slot]);
}

function differences(first, second) {
  const before = new Map(first.map(row => [stackKey(row), row]));
  const after = new Map(second.map(row => [stackKey(row), row]));
  const changes = [];
  for (const key of new Set([...before.keys(), ...after.keys()])) {
    const a = before.get(key), b = after.get(key);
    if (a && b && a.quantity === b.quantity) continue;
    const { actor, item, name, slot, guid, parent } = b || a;
    changes.push({ actor, item, name, slot, guid, parent, before: a?.quantity ?? null, after: b?.quantity ?? null });
  }
  return changes;
}

function requestedItems(args, legacy) {
  if (legacy && (!args.item || args.items !== undefined)) throw Error('请选择一个已有的随身物品叠。');
  if (!legacy && args.item !== undefined) throw Error('合并保存使用物品清单 items。');
  const items = legacy ? [{ ...args.item, item: args.item.item ?? hex(cigarettes) }] :
    (args.items === undefined ? [] : args.items);
  if (!Array.isArray(items)) throw Error('物品清单无效。');
  const seen = new Set();
  return items.map(r => {
    const spec = r && [...limits.keys()].find(hash => hex(hash) === r.item);
    if (!spec || !['jason','lucia'].includes(r.actor) || typeof r.guid !== 'string' || typeof r.parent !== 'string') {
      throw Error('请选择所列角色已识别的物品叠。');
    }
    const key = r.actor + '/' + r.item, max = limits.get(spec), name = itemNames.get(spec);
    if (seen.has(key)) throw Error('同一角色的同种物品不能重复提交。');
    if (!Number.isSafeInteger(r.quantity) || r.quantity < 1 || r.quantity > max) throw Error(name + '数量须为 1 至 ' + max + ' 之间的整数。');
    if (r.before === r.quantity) throw Error(name + '的目标数量与当前数量相同。');
    seen.add(key);
    return { actor: r.actor, item: r.item, name, guid: r.guid, parent: r.parent, before: r.before, quantity: r.quantity };
  });
}

function matchItems(doc, items, expected) {
  if (!items.length) return [];
  const { editable } = inspectInventory(doc);
  return items.map(item => {
    const row = editable.find(r => r.actor === item.actor && r.item === item.item &&
      r.guid === item.guid && r.parent === item.parent);
    if (!row || row.quantity !== item[expected]) throw Error(item.name + '的物品叠已变化，请重新读取来源档。');
    return { path: row.quantityPath, value: item.quantity };
  });
}

function missionState(doc) {
  const name = 'Behind on Payments';
  const blocks = doc.root.ScriptSaveBlocks.filter(b => b['$0x24d043f2']?.['$0x5299e475']);
  const records = blocks.length === 1 ? blocks[0]['$0x24d043f2']['$0x5299e475']?.['$0x45a134ec']?.['$0x7ed0c5af'] : null;
  const best = readStats(doc, joaat('ft_up_mmrent'), { best: 'bestcompletiontime' }).best?.value;
  if (!Array.isArray(records) || best === undefined || records.some(r =>
    !/^0x[0-9a-f]{8}$/i.test(r?.['$0xea0ddfb4']?.$data) || !Number.isSafeInteger(r['$0x56a4ee91']))) {
    return { name, state: 'unknown' };
  }
  const hits = records.filter(r => r['$0xea0ddfb4'].$data.toLowerCase() === '0xcc9c15c2');
  if (!hits.length && best === 0) return { name, state: 'unrecorded' };
  if (hits.length === 1 && [1, 3].includes(hits[0]['$0x56a4ee91']) && best > 0) {
    return { name, state: 'completed' };
  }
  return { name, state: 'unknown' };
}

module.exports = { inspectInventory, differences, requestedItems, matchItems, missionState };
