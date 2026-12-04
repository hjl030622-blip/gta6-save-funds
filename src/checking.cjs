'use strict';

const { readInventories, at, column, exact, K } = require('./vendor-story/vendor/checker/inventory-model.cjs');
const { joaat } = require('./vendor-story/vendor/workshop/hash.cjs');
const { ownerStats } = require('./wallet.cjs');

// Each membership upgrade adds a box to the existing account. Fill them in
// game order and never introduce a box for a tier the player hasn't unlocked.
const tiers = [
  { box: 0x26457c8e, slot: 0x006854cf, capacity: 15000 },
  { box: 0x33894998, slot: 0x81cc2559, capacity: 85000 },
  { box: 0x00fc0216, slot: 0x9e5f7b71, capacity: 400000 },
  { box: 0xdb44180c, slot: 0x33aff5cf, capacity: 1500000 },
];
const cashItem = joaat('currency_cash');
const bankSlot = joaat('slotid_banks');
const boxSlot = joaat('slotid_currency_cash_container');
const ledgerDelta = '$0xa662d8be';
const ledgerBalance = '$0x818f6f6d';
const ledgerId = '$0x9d8e7980';
const int32 = value => Number.isInteger(value) && value >= -2147483648 && value <= 2147483647;

function checkingBoxes(doc) {
  const inventories = readInventories(doc);
  const roots = inventories.flatMap(inv => inv.rows
    .filter(row => row.itemHash === joaat('bank_checking'))
    .map(root => ({ inv, root })));
  if (roots.length !== 1) throw Error('无法唯一定位共享活期账户。');
  const { inv, root } = roots[0];
  if (!root.registered || root.slotHash !== bankSlot) throw Error('活期账户登记或槽位异常。');
  const children = row => inv.rows.filter(r => r.parentRow === row.row && r.row !== row.row);
  const boxes = children(root).map(row => {
    const tier = tiers.findIndex(t => t.box === row.itemHash);
    if (tier < 0 || !row.registered || row.slotHash !== boxSlot) {
      throw Error('活期账户含有非标准钱盒，无法确认可消费余额。');
    }
    const entries = children(row);
    if (entries.length > 1) throw Error('发现多堆叠活期钱盒，仅支持每盒一条现金记录的常规账户。');
    const entry = entries[0];
    const spec = tiers[tier];
    if (entry && (!entry.registered || entry.itemHash !== cashItem || entry.slotHash !== spec.slot ||
        entry.quantity < 0 || entry.quantity > spec.capacity)) throw Error('活期钱盒中的现金记录不符合已知结构。');
    return { tier, row, entry, spec };
  }).sort((a, b) => a.tier - b.tier);
  if (!boxes.length || new Set(boxes.map(box => box.tier)).size !== boxes.length) {
    throw Error('活期账户缺少已登记的钱盒，或含有重复的钱盒等级。');
  }
  return {
    inv, boxes, cash: boxes.reduce((v, b) => v + (b.entry?.quantity || 0), 0),
    max: boxes.reduce((v, b) => v + b.spec.capacity, 0),
  };
}

function pendingBalance(inv) {
  const accounts = inv.rows.filter(row => row.itemHash === 0x72151ac3);
  if (!accounts.length) return 0;
  if (accounts.length !== 1 || !accounts[0].registered || accounts[0].slotHash !== bankSlot) throw Error('待入账账户无法核对。');
  const entries = inv.rows.filter(row => row.parentRow === accounts[0].row && row.row !== accounts[0].row);
  if (entries.some(row => !row.registered || row.itemHash !== cashItem ||
    row.slotHash !== joaat('slotid_currency') || row.quantity < 0)) throw Error('待入账金额无法核对。');
  return entries.reduce((v, row) => v + row.quantity, 0);
}

function ledger(doc, cash) {
  const wrapper = '$0x24d043f2', block = '$0x6296c122', inner = '$0x45a134ec', checking = '$0x1e1e8a08';
  const indexes = doc.root.ScriptSaveBlocks.flatMap((o, i) => o[wrapper]?.[block] ? [i] : []);
  if (indexes.length !== 1) throw Error('无法唯一定位银行流水。');
  const path = ['ScriptSaveBlocks', indexes[0], wrapper, block, inner, checking];
  const entries = at(doc.root, path);
  if (!Array.isArray(entries) || !entries.length) throw Error('活期账户没有可核对的流水。');
  for (const [i, e] of entries.entries()) {
    const previous = entries[i - 1];
    if (!int32(e[ledgerDelta]) || !int32(e[ledgerBalance]) || e[ledgerBalance] < 0 ||
        !Number.isSafeInteger(e[ledgerId]) || (previous &&
        (previous[ledgerId] >= e[ledgerId] || previous[ledgerBalance] + e[ledgerDelta] !== e[ledgerBalance]))) {
      throw Error('现有活期流水次序或余额关系异常。');
    }
  }
  const last = entries.at(-1);
  if (last[ledgerBalance] !== cash) throw Error('最后一笔活期流水与可消费余额不一致。');
  return { last, path: [...path, entries.length - 1] };
}

function verifiedMirrors(doc, cash, pending) {
  const mirrors = [];
  for (const actor of ['lucia', 'jason']) {
    const s = ownerStats(doc, actor);
    if (!s.bank || !s.pocket || !s.total || ![cash, cash + pending].includes(s.bank.value)) continue;
    const base = s.bank.value + s.pocket.value;
    if (s.total.value === base || (s.stash && s.total.value === base + s.stash.value)) {
      mirrors.push(s.bank, s.total);
    }
  }
  if (!mirrors.length) throw Error('未找到与当前活期余额及个人总额一致的银行统计。');
  return mirrors;
}

function inspectChecking(doc) {
  let account;
  try {
    account = checkingBoxes(doc);
    ledger(doc, account.cash);
    verifiedMirrors(doc, account.cash, pendingBalance(account.inv));
    return { cash: account.cash, max: account.max, available: true, reason: '' };
  } catch (error) {
    return { cash: account?.cash ?? null, max: account?.max ?? 0, available: false, reason: error.message };
  }
}

function appendCash(doc, inv, fills) {
  if (!fills.length) return [];
  if (inv.registrationCount + fills.length > 5328) throw Error('角色物品栏已满，无法补充空钱盒。');
  const path = inv.inventoryPath;
  const owner = at(doc.root, path);
  const columns = {};
  for (const key of [K.guid, K.parent, K.item, K.slot, K.qty, K.flag]) {
    columns[key] = column(owner[K.main][key], [...path, K.main, key]);
  }
  const parents = column(owner[K.parents], [...path, K.parents]);
  const parentIds = parents.values.map((v, i) => exact(doc, [...parents.path, i], v));
  const registers = column(owner[K.registration], [...path, K.registration]);
  // Compare original 64-bit tokens, including identifiers outside this inventory.
  const maxLow = new Map();
  for (const { token } of doc.numbers.values()) {
    if (!/^-?\d+$/.test(token)) continue;
    const n = BigInt.asUintN(64, BigInt(token));
    const hi = n >> 32n, low = n & 0xffffffffn;
    if (low > (maxLow.get(hi) ?? -1n)) maxLow.set(hi, low);
  }
  const appends = [];
  const add = (column, token) => appends.push({ path: column.path, token: String(token) });
  for (const [i, { box, amount }] of fills.entries()) {
    const { path: idsPath, values } = columns[K.guid];
    const boxGuid = exact(doc, [...idsPath, box.row.row], values[box.row.row]);
    let parentIndex = parentIds.indexOf(boxGuid);
    if (parentIndex !== parentIds.lastIndexOf(boxGuid)) throw Error('钱盒父索引重复。');
    if (parentIndex === -1) {
      parentIndex = parentIds.length;
      parentIds.push(boxGuid);
      add(parents, boxGuid);
    }
    const hi = BigInt.asUintN(64, BigInt(boxGuid)) >> 32n;
    const low = maxLow.get(hi) + 3n; // +1 and +2 are reserved by the two wallet plans.
    if (low > 0xffffffffn) throw Error('钱盒编号空间不足。');
    maxLow.set(hi, low);
    const registration = (inv.rows.length + i) * 16 + 1;
    if (registers.values.includes(registration)) throw Error('新的活期现金行登记位置被占用。');
    add(columns[K.guid], BigInt.asIntN(64, (hi << 32n) | low));
    add(columns[K.parent], parentIndex);
    add(columns[K.item], cashItem);
    add(columns[K.slot], box.spec.slot);
    add(columns[K.qty], amount);
    add(columns[K.flag], false);
    add(registers, registration);
  }
  return appends;
}

function planChecking(doc, amount) {
  const {inv, boxes, cash, max} = checkingBoxes(doc);
  if (!Number.isSafeInteger(amount) || amount < 0 || amount > max) {
    throw Error('活期余额必须为 0 至 ' + max + ' 的整数。');
  }
  const {last, path} = ledger(doc, cash);
  const mirrors = verifiedMirrors(doc, cash, pendingBalance(inv));
  const difference = amount - cash;
  if (!difference) return { changes: [], appends: [] };
  const changes = [], fills = [];
  let remaining = amount;
  for (const box of boxes) {
    const value = Math.min(remaining, box.spec.capacity);
    remaining -= value;
    if (box.entry) {
      if (value !== box.entry.quantity) changes.push({path: box.entry.quantityPath, value});
    } else if (value) fills.push({box, amount: value});
  }
  for (const m of mirrors) {
    const value = m.value + difference;
    if (value < 0 || !Number.isSafeInteger(value)) throw Error('个人银行统计超出范围。');
    changes.push({path: m.path, value});
  }
  const delta = last[ledgerDelta] + difference;
  if (!int32(delta)) throw Error('最后一笔活期流水差额超出范围。');
  changes.push({path: [...path, ledgerDelta], value: delta}, {path: [...path, ledgerBalance], value: amount});
  return { changes, appends: appendCash(doc, inv, fills) };
}

module.exports = { inspectChecking, planChecking };
