'use strict';

const { K, readInventories, column, at, exact } = require('./vendor-story/vendor/checker/inventory-model.cjs');
const { joaat } = require('./vendor-story/vendor/workshop/hash.cjs');
const { actorInventory, readStats } = require('./wallet.cjs');

const cigarettes = joaat('consumable_pocket_cigarettes_001');
const pocket = joaat('slotid_pocket');
const characterList = '$0x1085013f';
const itemNames = new Map([
  [cigarettes, '香烟'], [joaat('consumable_pocket_pills_001'), 'Zombix'],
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
    const matches = bag.rows.filter(r => r.itemHash === cigarettes);
    for (const row of bag.rows) {
      if (!row.registered) continue;
      const stack = { actor, item: hex(row.itemHash), name: itemNames.get(row.itemHash) || '',
        slot: hex(row.slotHash), guid: ids[row.row], parent: parents[indices[row.row]], quantity: row.quantity };
      stacks.push(stack);
      if (matches.length === 1 && row.itemHash === cigarettes && row.slotHash === pocket &&
          !row.equipped && stack.parent === owner && row.quantity >= 1 && row.quantity <= 40) {
        editable.push({ ...stack, min: 1, max: 40, quantityPath: row.quantityPath });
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

function existingStack(doc, request, expected) {
  const row = inspectInventory(doc).editable.find(r => r.actor === request.actor &&
    r.guid === request.guid && r.parent === request.parent);
  if (!row || row.quantity !== expected) throw Error('所选角色的香烟叠已变化，或本档无法确认该物品叠。请重新对比。');
  if (!Number.isSafeInteger(request.quantity) || request.quantity < row.min || request.quantity > row.max) {
    throw Error('香烟数量须为 1 至 40 之间的整数。');
  }
  return row;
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

module.exports = { inspectInventory, differences, existingStack, missionState };
