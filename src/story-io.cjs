'use strict';

const assert = require('node:assert/strict');
const storage = require('./vendor-story/lib/storage.cjs');
const story = require('./vendor-story/lib/story.cjs');
const { parseDocument, patchNumbers } = require('./vendor-story/vendor/jsav-document.cjs');
const { inspectWallets, planWallet, planEmptyWallet } = require('./wallet.cjs');
const { inspectChecking, planChecking } = require('./checking.cjs');
const { appendValues } = require('./append-rows.cjs');
const { inspectInventory, differences, matchItems, missionState } = require('./inventory.cjs');

const HEADER_BYTES = 0x170;
const SLOT_NUMBER = 0x15c;
const HEADER_CHECKSUM = 0x160;

// Same signed-byte Jenkins checksum used by the ASAV metadata format.
function jenkins(bytes, seed = 0) {
  let hash = seed;
  for (const byte of bytes) {
    hash = (hash + (byte < 128 ? byte : byte - 256)) >>> 0;
    hash = (hash + (hash << 10)) >>> 0;
    hash ^= hash >>> 6;
  }
  hash = (hash + (hash << 3)) >>> 0;
  hash ^= hash >>> 11;
  return (hash + (hash << 15)) >>> 0;
}

function openVerified(container, codec) {
  assert.equal(container.source, 'victory', '请选择 Darner 存档槽位目录。');
  const data = container.data;
  assert.equal(data.readUInt32LE(SLOT_NUMBER), Number(container.meta.slot.slice(4)),
    '存档头的槽位名称和编号不一致。');
  assert.equal(data[0x152], container.meta.slot === 'SARC0015' ? 1 : 0,
    '存档头的自动保存标记和槽位编号不一致。');
  const opened = story.openStory(data, codec);
  return { container, opened };
}

function describe(opened) {
  const { slot, title, savedUnixSeconds, completionPercent } = opened.meta;
  const wallets = { ...inspectWallets(opened.doc), checking: inspectChecking(opened.doc) };
  return { slot, title, savedUnixSeconds, completionPercent, wallets };
}

function saveReader(imagePath, withInventory = false) {
  const codec = story.codec(imagePath);
  return container => {
    const { opened } = openVerified(container, codec), summary = describe(opened);
    if (withInventory) {
      try { summary.stacks = inspectInventory(opened.doc).stacks; }
      catch (err) { summary.inventoryError = err.message; }
    }
    return summary;
  };
}

function readSave(imagePath, slotDir) {
  return saveReader(imagePath)(storage.load(slotDir));
}

function compareSaves(imagePath, first, second) {
  const codec = story.codec(imagePath);
  function snapshot(slot, withFunds) {
    const container = storage.load(slot.slotDir);
    if (container.meta.sha256 !== slot.hash) throw Error('存档内容已变化，请刷新后重新对比。');
    const { opened } = openVerified(container, codec);
    return { ...inspectInventory(opened.doc), mission: missionState(opened.doc),
      wallets: withFunds ? describe(opened).wallets : undefined };
  }
  const b = snapshot(second, true), a = first.slotDir === second.slotDir ? b : snapshot(first, false);
  return { changes: differences(a.stacks, b.stacks), missionA: a.mission, missionB: b.mission,
    wallets: b.wallets, editable: b.editable.map(({ quantityPath, ...stack }) => stack) };
}

function nativeFiles(container) {
  const archive = storage.encode(container);
  const files = { manifest: archive.subarray(12, 12 + archive.readUInt32LE(8)) };
  container.blobs.forEach((blob, i) => { files[i] = blob; });
  return files;
}

function makeManualCopy(imagePath, sourceSlotDir, manualTemplateDir, newSlotName, title, amounts, items = []) {
  assert(story.slotOK(newSlotName) && newSlotName !== 'SARC0015', '目标必须是手动槽位。');
  assert(typeof title === 'string' && title.length >= 1 && title.length <= 127 &&
    title.isWellFormed() && !/[\u0000-\u001f]/u.test(title), '存档标题无效。');

  const codec = story.codec(imagePath);
  const source = openVerified(storage.load(sourceSlotDir), codec);
  const template = manualTemplateDir === sourceSlotDir ? source : openVerified(storage.load(manualTemplateDir), codec);
  assert(template.opened.meta.slot !== 'SARC0015', '请选择一个手动槽位作为格式模板。');

  const before = describe(source.opened);
  let parsed = source.opened.doc;
  const quantityChanges = matchItems(parsed, items, 'before');
  if (quantityChanges.length) parsed = parseDocument(patchNumbers(parsed, quantityChanges));
  // Checking and pocket cash share a total in the character statistics.
  // Plan each edit against the preceding result, including newly appended inventory rows.
  for (const actor of ['checking', 'jason', 'lucia']) {
    if (!Object.hasOwn(amounts, actor)) continue;
    const amount = amounts[actor];
    const wallet = before.wallets[actor];
    assert(wallet.available, wallet.reason || '存档中没有可修改的资金项目。');
    assert(Number.isSafeInteger(amount) && amount >= 0 && amount <= (wallet.max ?? 20000),
      '目标金额超出该存档的范围。');
    if (wallet.cash === amount) continue;
    const { changes, appends } = actor === 'checking' ? planChecking(parsed, amount) : {
      changes: planWallet(parsed, actor, amount), appends: planEmptyWallet(parsed, actor, amount),
    };
    const signedLedgerAmount = p => actor === 'checking' && p.includes('$0x6296c122') &&
      p.includes('$0x1e1e8a08') && p.at(-1) === '$0xa662d8be';
    if (changes.length) parsed = parseDocument(patchNumbers(parsed, changes, signedLedgerAmount));
    if (appends.length) parsed = parseDocument(appendValues(parsed, appends));
  }
  const patched = parsed.data;
  const normalSize = Math.ceil((parsed.end + 2) / 16) * 16;

  const donorHeader = Buffer.from(template.container.data.subarray(0, HEADER_BYTES));
  // Give a newly written manual save its own timestamp for oldest-first rotation.
  const savedAt = BigInt(Math.floor(Date.now() / 1000));
  donorHeader.writeBigUInt64LE(savedAt, 32);
  source.container.data.copy(donorHeader, 340, 340, 348);
  donorHeader.writeUInt32LE(Number(newSlotName.slice(4)), SLOT_NUMBER);
  donorHeader.write(newSlotName, 296, 8, 'ascii');
  donorHeader.fill(0, HEADER_CHECKSUM, HEADER_CHECKSUM + 4);
  donorHeader.writeUInt32LE(jenkins(donorHeader, 0x4bf672ed), HEADER_CHECKSUM);

  const converted = story.fromDecoded(template.container.data, template.opened,
    patched.subarray(0, parsed.end), donorHeader, codec);
  const renamed = story.rebuild(converted.data, codec, converted.opened, { slot: newSlotName, title });
  const result = storage.update(template.container, renamed.data);
  const expected = Buffer.alloc(normalSize);
  patched.copy(expected, 0, 0, parsed.end);
  assert(renamed.opened.plain.equals(expected), '转换后全文与预期不一致。');
  assert.equal(result.data.readUInt32LE(SLOT_NUMBER), Number(newSlotName.slice(4)));
  const after = describe(renamed.opened);
  matchItems(renamed.opened.doc, items, 'quantity');
  for (const actor of Object.keys(before.wallets)) {
    const expectedCash = amounts[actor] ?? before.wallets[actor].cash;
    assert.equal(after.wallets[actor].cash, expectedCash, '新存档回读金额与预期不一致。');
    if (Object.hasOwn(amounts, actor)) assert(after.wallets[actor].available, '新存档资金统计未通过核对。');
  }
  assert.equal(after.savedUnixSeconds, savedAt.toString());
  assert.equal(after.completionPercent, before.completionPercent);
  assert.equal(after.slot, newSlotName);
  assert.equal(after.title, title);

  function verify(savedVersionDir) {
    const saved = openVerified(storage.load(savedVersionDir), codec);
    assert.deepEqual(saved.container.names, result.names, '回读清单发生变化。');
    assert.deepEqual(saved.container.blobs, result.blobs, '回读文件发生变化。');
    assert(saved.opened.plain.equals(expected), '回读解码全文不一致。');
    matchItems(saved.opened.doc, items, 'quantity');
    assert.deepEqual(describe(saved.opened), after, '回读存档摘要不一致。');
  }
  const changes = Object.entries(amounts).map(([account, value]) => ({
    account, before: before.wallets[account].cash, after: value,
  }));
  for (const item of items) changes.push({ actor: item.actor, item: item.name, before: item.before, after: item.quantity });
  return { files: nativeFiles(result), verify, changes, hash: result.meta.sha256, sourceHash: source.container.meta.sha256 };
}

module.exports = { readSave, saveReader, makeManualCopy, nativeFiles, compareSaves };
