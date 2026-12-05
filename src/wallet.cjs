'use strict';

const { readInventories, column, at, exact, K } = require('./vendor-story/vendor/checker/inventory-model.cjs');
const { joaat } = require('./vendor-story/vendor/workshop/hash.cjs');

const characters = { lucia: 0, jason: 1 };
const codeWrapper = '$0x7a47cb05';
const inventoryBlock = '$0xd3f59a5e';
const inventoriesKey = '$0x789bdd41';
const statsBlock = '$0x0635cbd9';
const moneyTable = '$0x97232209';
const cashItem = joaat('currency_cash');
const cashSlot = joaat('slotid_currency_cash_20000');
const boxItem = joaat('currency_container_wallet_001');
const boxSlot = joaat('slotid_currency_cash_container');
const walletItem = joaat('currency_container_wallet');

function actorInventory(inventories, actor) {
  const matches = inventories.filter(({inventoryPath: p}) =>
    p.length === 6 && p[0] === 'CodeSaveBlocks' && p[2] === codeWrapper &&
    p[3] === inventoryBlock && p[4] === inventoriesKey && p[5] === characters[actor]);
  if (matches.length !== 1) throw Error('无法唯一识别角色物品栏。');

  return matches[0];
}

function findWallet(inventories, actor) {
  const inventory = actorInventory(inventories, actor);
  const { rows } = inventory;
  // readInventories resolves parent rows using the original 64-bit GUID tokens.
  const roots = rows.filter(row => row.itemHash === walletItem && row.registered);
  if (roots.length !== 1) throw Error('无法唯一识别角色的钱包。');
  const boxes = rows.filter(row => row.parentRow === roots[0].row && row.registered &&
    row.itemHash === boxItem && row.slotHash === boxSlot);
  if (boxes.length !== 1) throw Error('无法唯一识别钱包中的钱盒。');
  const box = boxes[0];
  const contents = rows.filter(row => row.parentRow === box.row);
  if (!contents.length) return { quantity: 0, inventory, box };
  const [cash] = contents;
  if (contents.length !== 1 || !cash.registered || cash.itemHash !== cashItem || cash.slotHash !== cashSlot) {
    throw Error('钱盒中的现金行结构无法确认。');
  }
  if (cash.quantity < 0 || cash.quantity > 20000) throw Error('现有钱包金额超出支持范围。');
  return cash;
}

function readStats(doc, ownerHash, fields) {
  const blocks = doc.root.CodeSaveBlocks;
  const indexes = blocks.flatMap((entry, i) => entry[codeWrapper]?.[statsBlock] ? [i] : []);
  if (indexes.length !== 1) return {};
  const section = blocks[indexes[0]][codeWrapper][statsBlock];
  const owners = section['$0xe93457ea']?.$data;
  const names = section['$0x50983a95']?.$data;
  const qualifiers = section['$0x592f1d24']?.$data;
  const table = section[moneyTable];
  if (!Array.isArray(owners) || !Array.isArray(names) || !table || !Array.isArray(qualifiers)) return {};
  const owner = owners.indexOf(ownerHash);
  if (owner < 0 || owners.lastIndexOf(ownerHash) !== owner) return {};
  const ids = table['$0x92f37a48']?.$data;
  const ownerIndices = table['$0x46be9d78']?.$data;
  const qualifierIndices = table['$0x4d20ff5b']?.$data;
  const valueKey = '$0x450ce2f0';
  const basePath = ['CodeSaveBlocks', indexes[0], codeWrapper, statsBlock, moneyTable, valueKey];
  if (!table[valueKey]) return {};
  const values = column(table[valueKey], basePath);
  if ([ids, ownerIndices, qualifierIndices].some(a => !Array.isArray(a) || a.length !== values.values.length)) return {};

  const result = {};
  for (const [field, name] of Object.entries(fields)) {
    const hash = joaat(name);
    const id = names.indexOf(hash);
    if (id < 0 || names.lastIndexOf(hash) !== id) continue;
    const rows = ids.flatMap((entryId, i) => entryId === id && ownerIndices[i] === owner &&
      qualifiers[qualifierIndices[i]] === 0 ? [i] : []);
    if (rows.length !== 1) continue;
    const path = [...values.path, rows[0]];
    const token = doc.numbers.get(JSON.stringify(path));
    if (!token || !/^(0|[1-9]\d*)$/.test(token.token) || !Number.isSafeInteger(token.value)) continue;
    result[field] = { value: token.value, path };
  }
  return result;
}

function ownerStats(doc, actor) {
  return readStats(doc, joaat('char' + actor), { pocket: 'moneyownednowpocket',
    bank: 'moneyownednowbank', stash: 'moneyownednowstash', total: 'moneyownednow' });
}

function resolve(doc, inventories, actor) {
  const wallet = findWallet(inventories, actor);
  const stats = ownerStats(doc, actor);
  // A dormant character's cached pocket can lag behind the inventory. Identify
  // the cash portion actually included in their total before changing that total.
  const bases = new Set();
  if (stats.bank && stats.total) {
    const nonCash = new Set([stats.bank.value]);
    if (stats.stash) nonCash.add(stats.bank.value + stats.stash.value);
    for (const base of nonCash) {
      const pocket = stats.total.value - base;
      if (pocket === stats.pocket?.value || pocket === wallet.quantity) bases.add(base);
    }
  }
  const totalBase = bases.size === 1 ? [...bases][0] : null;
  if (wallet.box && (stats.pocket?.value !== 0 || totalBase === null)) {
    throw Error('找到了空钱盒，但本人统计无法确认随身现金为零。');
  }
  return {wallet, stats, totalBase};
}

function inspectWallets(doc) {
  const result = {};
  let inventories;
  for (const actor of Object.keys(characters)) {
    try {
      inventories ??= readInventories(doc);
      const {wallet, stats, totalBase} = resolve(doc, inventories, actor);
      const notes = [];
      if (!stats.pocket) notes.push('未能确认随身现金统计。');
      if (totalBase === null) notes.push('总额构成未确认，保留原统计值。');
      result[actor] = { cash: wallet.quantity, available: true, reason: notes.join('') };
    } catch (error) {
      result[actor] = { cash: null, available: false, reason: error.message };
    }
  }
  return result;
}

function checkTarget(actor, amount) {
  if (!Object.hasOwn(characters, actor)) throw Error('请选择露西亚或杰森。');
  if (!Number.isSafeInteger(amount) || amount < 0 || amount > 20000) throw Error('金额必须为 0 至 20000 的整数。');
}

function planWallet(doc, actor, amount) {
  checkTarget(actor, amount);
  const {wallet, stats, totalBase} = resolve(doc, readInventories(doc), actor);
  const plan = [];
  if (wallet.quantityPath && wallet.quantity !== amount) plan.push({ path: wallet.quantityPath, value: amount });
  if (stats.pocket && stats.pocket.value !== amount) plan.push({ path: stats.pocket.path, value: amount });
  if (totalBase !== null && stats.total.value !== totalBase + amount) {
    if (!Number.isSafeInteger(totalBase + amount)) throw Error('更新后的总额超出精确整数范围。');
    plan.push({ path: stats.total.path, value: totalBase + amount });
  }
  return plan;
}

function unusedGuid(doc, boxGuid, actor) {
  // Use an existing namespace. Also reserve different sequence offsets if both
  // roles receive new cash rows in plans made against the same source document.
  const boxBits = BigInt.asUintN(64, BigInt(boxGuid));
  const prefix = boxBits >> 32n;
  const lowMask = 0xffffffffn;
  let last = boxBits & lowMask;
  for (const {token} of doc.numbers.values()) {
    if (!/^-?\d+$/.test(token)) continue;
    const bits = BigInt.asUintN(64, BigInt(token));
    if (bits >> 32n === prefix && (bits & lowMask) > last) last = bits & lowMask;
  }
  const next = last + 1n + BigInt(characters[actor]);
  if (next > lowMask) throw Error('无法分配同组唯一的现金 GUID。');
  return BigInt.asIntN(64, (prefix << 32n) | next).toString();
}

function planEmptyWallet(doc, actor, amount) {
  checkTarget(actor, amount);
  if (amount === 0) return [];
  const {wallet} = resolve(doc, readInventories(doc), actor);
  if (!wallet.box) return [];
  const {inventory, box} = wallet;
  if (inventory.registrationCount >= 5328) throw Error('角色物品栏已满，无法添加现金行。');
  const p = inventory.inventoryPath;
  const owner = at(doc.root, p);
  const main = owner[K.main];
  const data = key => column(main[key], [...p, K.main, key]);
  const guids = data(K.guid);
  const boxGuid = exact(doc, [...guids.path, box.row], guids.values[box.row]);
  const parents = column(owner[K.parents], [...p, K.parents]);
  const registers = column(owner[K.registration], [...p, K.registration]);
  const registration = inventory.rows.length * 16 + 1;
  if (registers.values.includes(registration)) throw Error('新的现金行登记位置已被占用。');
  const matches = parents.values.flatMap((value, i) =>
    exact(doc, [...parents.path, i], value) === boxGuid ? [i] : []);
  if (matches.length > 1) throw Error('钱盒有多个父标识索引，无法安全添加现金。');
  const plan = [];
  if (!matches.length) plan.push({ path: parents.path, token: boxGuid });
  const row = [
    [K.guid, unusedGuid(doc, boxGuid, actor)], [K.parent, matches[0] ?? parents.values.length],
    [K.item, cashItem], [K.slot, cashSlot], [K.qty, amount], [K.flag, false],
  ];
  for (const [key, value] of row) plan.push({ path: data(key).path, token: String(value) });
  plan.push({ path: registers.path, token: String(registration) });
  return plan;
}

module.exports = { inspectWallets, planWallet, planEmptyWallet, ownerStats, actorInventory, readStats };
