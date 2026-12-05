'use strict';

const fs = require('node:fs');
const path = require('node:path');
const { load, encode, sha } = require('./vendor-story/lib/storage.cjs');
const { readSave, saveReader, makeManualCopy, nativeFiles, compareSaves } = require('./story-io.cjs');
const { differences, requestedItems } = require('./inventory.cjs');

const manualName = /^SARC00(?:0[0-9]|1[0-4])$/;
const labels = { jason: '杰森随身现金', lucia: '露西亚随身现金', checking: '共享银行活期' };

function formatError(err) {
  const text = String(err.message || err);
  if (/title image fingerprint|supported Xbox title image/i.test(text)) return '格式参考不匹配，请选择工具附带的 ASAV-v2.bin。';
  if (/ASAV version|ASAV header layout|packed ASAV/i.test(text)) return 'ASAV 文件头的版本或布局无法识别。' + text;
  if (/manifest|paired story blobs|readable story version/i.test(text)) return '槽位清单或数据文件不完整。' + text;
  if (/checksum|padding|story integrity|trailer|JSAV|story sizes/i.test(text)) return '存档内容或校验数据无法识别。' + text;
  return text;
}

function slotFolder(slot) {
  let hash = 0xcbf29ce484222325n;
  for (const byte of Buffer.from(slot, 'ascii')) {
    hash = BigInt.asUintN(64, (hash ^ BigInt(byte)) * 0x100000001b3n);
  }
  return slot + '~' + hash.toString(16).padStart(16, '0');
}

function findRoot() {
  const saves = path.join(process.env.LOCALAPPDATA, 'darner', 'data', '7952987A', 'saves');
  if (!fs.existsSync(saves)) return '';
  const roots = [];
  for (const account of fs.readdirSync(saves, { withFileTypes: true })) {
    if (!account.isDirectory()) continue;
    const profile = path.join(saves, account.name, '00000000-0000-0000-0000-00007952987a');
    if (fs.existsSync(profile) && fs.statSync(profile).isDirectory()) roots.push(profile);
  }
  return roots.length === 1 ? roots[0] : '';
}

function findImage() {
  const home = process.env.GTA6_CASH_HOME || path.dirname(__dirname);
  return path.join(home, 'format-data', 'ASAV-v2.bin');
}

function listSlots(root, issues = []) {
  const slots = [];
  for (const entry of fs.readdirSync(root, { withFileTypes: true })) {
    if (!entry.isDirectory() || !/^SARC00(?:0[0-9]|1[0-5])~[0-9a-f]{16}$/.test(entry.name)) continue;
    const folder = path.join(root, entry.name);
    try {
      const save = load(folder);
      const { slot, title, savedUnixSeconds } = save.meta;
      const slotDir = path.join(folder, save.version);
      if (entry.name === slotFolder(slot) && fs.lstatSync(slotDir).isDirectory()) {
        const writtenMs = fs.statSync(path.join(slotDir, 'manifest')).mtimeMs;
        slots.push({ slot, title, savedUnixSeconds, slotDir, writtenMs, hash: save.meta.sha256 });
      } else throw Error('槽位编号与目录不匹配。');
    } catch (err) {
      // An incomplete revision is not a source. Its slot number remains occupied.
      issues.push({ slot: entry.name.split('~')[0], reason: formatError(err) });
    }
  }
  return slots.sort((a, b) => Number(b.savedUnixSeconds) - Number(a.savedUnixSeconds) || a.slot.localeCompare(b.slot));
}

function selectSlot(args, root, slots) {
  if (!args.slotDir) throw Error('请选择一个来源存档。');
  const selected = path.resolve(args.slotDir);
  const source = slots.find(s => s.slotDir.toLowerCase() === selected.toLowerCase());
  if (!source || path.dirname(path.dirname(selected)).toLowerCase() !== root.toLowerCase()) {
    throw Error('这个存档已经更新或移走。请刷新列表后重新选择。');
  }
  return source;
}

function destination(root, slots) {
  const used = new Set(fs.readdirSync(root).map(n => n.split('~')[0].toUpperCase()));
  for (let i = 0; i < 15; i++) {
    const name = 'SARC' + String(i).padStart(4, '0');
    if (!used.has(name)) return { slot: name, version: 'v1', previous: null };
  }
  const manual = slots.filter(s => s.slot !== 'SARC0015');
  if (manual.length !== 15) return { error: '有占用中的手动槽无法读取。请等游戏保存完成后刷新，再核对最旧存档。' };
  manual.sort((a, b) => Number(a.savedUnixSeconds) - Number(b.savedUnixSeconds) ||
    a.writtenMs - b.writtenMs || a.slot.localeCompare(b.slot));
  return replacement(manual[0]);
}

function replacement(previous) {
  const next = BigInt(path.basename(previous.slotDir).slice(1)) + 1n;
  if (next > 0xffffffffffffffffn) return { error: '槽位版本号已无法递增。' };
  return { slot: previous.slot, version: 'v' + next, previous };
}

function originalTarget(root, slots, name) {
  if (!manualName.test(name)) throw Error('只能还原原来的手动槽。');
  const current = slots.find(s => s.slot === name);
  if (current) return replacement(current);
  const occupied = fs.readdirSync(root).some(n => n.split('~')[0].toUpperCase() === name);
  if (occupied) return { error: '原槽正被占用且未能读出，暂时无法还原。' };
  return { slot: name, version: 'v1', previous: null };
}

function slotStamp(slot) {
  return slot ? [slot.slot, path.basename(slot.slotDir), slot.hash].join('/') : '';
}

function pinFile(root) {
  return path.join(backupDirs(root).profile, 'fixed-slot.txt');
}

function readPin(root) {
  try { return fs.readFileSync(pinFile(root), 'utf8').trim(); }
  catch (err) { if (err.code === 'ENOENT') return ''; throw err; }
}

function writePin(root, stamp) {
  const file = pinFile(root);
  if (!stamp) { fs.rmSync(file, { force: true }); return; }
  fs.mkdirSync(path.dirname(file), { recursive: true });
  const tmp = file + '.tmp';
  try {
    fs.writeFileSync(tmp, stamp, { flush: true });
    fs.renameSync(tmp, file);
  } finally { fs.rmSync(tmp, { force: true }); }
}

function saveTarget(root, slots, pin) {
  if (!pin) return destination(root, slots);
  const match = /^(SARC00(?:0[0-9]|1[0-4]))\/v[1-9]\d{0,19}\/[a-f0-9]{64}$/.exec(pin);
  if (!match) return { error: '固定测试槽记录无法识别。可点「解除固定」恢复普通保存。' };
  return originalTarget(root, slots, match[1]);
}

function stageFiles(root, slotName, revision, files, commit) {
  const members = Object.keys(files);
  if (!members.includes('manifest') || members.some(n => n !== 'manifest' && !/^\d+$/.test(n))) {
    throw Error('存档清单中存在无法识别的文件名。');
  }
  const temp = fs.mkdtempSync(path.join(root, '.cash-test-'));
  const staged = path.join(temp, slotFolder(slotName)), version = path.join(staged, revision);
  try {
    fs.mkdirSync(version, { recursive: true });
    for (const member of members) {
      fs.writeFileSync(path.join(version, member), files[member], { flag: 'wx', flush: true });
    }
    return commit({ temp, staged, version });
  } finally {
    try {
      if (fs.existsSync(temp) && fs.realpathSync(temp) === temp && path.dirname(temp) === root) {
        fs.rmSync(temp, { recursive: true, force: true, maxRetries: 3, retryDelay: 100 });
      }
    } catch { /* A blocked temporary folder must not turn a committed save into a failed retry. */ }
  }
}

function toolHome() {
  const appDir = process.env.GTA6_CASH_HOME || path.dirname(__dirname);
  return path.parse(appDir).root.toUpperCase() === 'D:\\' ? path.resolve(appDir) : 'D:\\Codex输出\\gtapc\\双角色现金工具';
}

function backupDirs(root) {
  const legacy = path.join(toolHome(), '覆盖前备份');
  return { legacy, profile: path.join(legacy, 'profile-' + sha(Buffer.from(root.toLowerCase())).slice(0, 32)) };
}

function backupRevision(root, previous, snapshot) {
  const base = backupDirs(root).profile;
  fs.mkdirSync(base, { recursive: true });
  const packed = encode(snapshot), revision = snapshot.version;
  const group = path.join(base, previous.slot + '-' + revision + '-' + sha(packed).slice(0, 16));
  const saved = path.join(group, slotFolder(previous.slot), revision);
  function verify(dir) {
    if (!encode(load(dir)).equals(packed)) throw Error('覆盖前备份回读校验失败。');
  }
  if (!fs.existsSync(group)) {
    stageFiles(base, previous.slot, revision, nativeFiles(snapshot), ({ temp, version }) => {
      verify(version);
      try { fs.renameSync(temp, group); }
      catch (err) { if (!fs.existsSync(group)) throw err; }
    });
  }
  verify(saved);
  return saved;
}

function publish(root, target, candidate, resolveTarget) {
  const backupTree = backupDirs(root).legacy.toLowerCase();
  if (root.toLowerCase() === backupTree || root.toLowerCase().startsWith(backupTree + path.sep)) {
    throw Error('当前目录属于覆盖前备份。请选择游戏存档目录作为写入位置。');
  }
  const folder = path.join(root, slotFolder(target.slot));
  const finalPath = path.join(folder, target.version);
  return stageFiles(root, target.slot, target.version, candidate.files, ({ temp, staged, version }) => {
    candidate.verify(version);
    function checkCurrent() {
      const slots = listSlots(root);
      const now = resolveTarget(slots);
      if (now.slot !== target.slot || now.version !== target.version || now.previous?.hash !== target.previous?.hash) {
        throw Error('槽位在保存期间已变更。请刷新后重试。');
      }
    }
    checkCurrent();
    if (!target.previous) {
      fs.renameSync(staged, folder);
      return { path: finalPath, overwritten: false };
    }
    const old = target.previous;
    const snapshot = load(old.slotDir);
    if (snapshot.meta.sha256 !== old.hash) throw Error('即将覆盖的旧档已更新，请刷新后重试。');
    const backupPath = backupRevision(root, old, snapshot);
    checkCurrent();
    // Publish the complete next revision while the old one is still readable.
    const oldNumber = BigInt(snapshot.version.slice(1));
    if (fs.readdirSync(folder).some(n => /^v[1-9]\d{0,19}$/.test(n) && BigInt(n.slice(1)) > oldNumber)) {
      throw Error('游戏正在提交这个槽位的下一版。请刷新后重试。');
    }
    fs.renameSync(version, finalPath);
    // Retire only the exact revision we backed up. An open game may already have advanced it.
    try {
      const members = fs.readdirSync(old.slotDir, { withFileTypes: true });
      if (load(folder).version === target.version && members.length === snapshot.blobs.length + 1 &&
          members.every(f => f.isFile() && (f.name === 'manifest' || /^\d+$/.test(f.name))) &&
          encode(load(old.slotDir)).equals(encode(snapshot))) {
        fs.renameSync(old.slotDir, path.join(temp, 'backed-up-revision'));
      }
    } catch { /* The new revision is committed. A busy old revision can stay in its slot. */ }
    return { path: finalPath, overwritten: true, previousTitle: old.title, backupPath,
      backupName: path.basename(path.dirname(path.dirname(backupPath))) };
  });
}

function requestedAmounts(args, hasItems) {
  const single = args.actor !== undefined || args.amount !== undefined;
  if (single && args.amounts !== undefined) throw Error('请只提交一组目标金额。');
  const amounts = args.amounts === undefined ? (single ? { [args.actor]: args.amount } : {}) : args.amounts;
  if (!amounts || typeof amounts !== 'object' || Array.isArray(amounts) || (!hasItems && !Object.keys(amounts).length)) {
    throw Error('请至少输入一个目标金额。');
  }
  for (const [actor, value] of Object.entries(amounts)) {
    if (!['jason','lucia','checking'].includes(actor) || !Number.isSafeInteger(value) || value < 0) {
      throw Error('请选择有效的资金项目并输入非负整数。');
    }
    if (actor !== 'checking' && value > 20000) throw Error('随身现金上限为 20,000 美元。');
  }
  return amounts;
}

function destinationKey(target) {
  return [target.slot, target.version, target.previous?.hash ?? ''].join('/');
}

const groupName = /^(SARC00(?:0[0-9]|1[0-4]))-(v[1-9]\d{0,19})-([0-9a-f]{16})$/;

function openBackup(root, scope, name) {
  const match = groupName.exec(name);
  if (!match || !['profile', 'legacy'].includes(scope)) throw Error('请选择列表中的手动档备份。');
  const [, slot, version, digest] = match;
  const dir = path.join(backupDirs(root)[scope], name, slotFolder(slot), version);
  if (fs.realpathSync(dir).toLowerCase() !== dir.toLowerCase()) throw Error('备份目录已移动。');
  const save = load(dir);
  if (save.meta.slot !== slot || sha(encode(save)).slice(0, 16) !== digest) throw Error('备份内容与建立时的校验值不一致。');
  return { dir, save };
}

function listBackups(root, slots, requestedName) {
  const rows = [];
  for (const [scope, base] of Object.entries(backupDirs(root))) {
    if ((requestedName && scope !== 'profile') || !fs.existsSync(base)) continue;
    for (const entry of fs.readdirSync(base, { withFileTypes: true })) {
      const match = groupName.exec(entry.name);
      if (!entry.isDirectory() || !match || (requestedName && entry.name !== requestedName)) continue;
      const slot = match[1], row = { scope, name: entry.name, slot, version: match[2] };
      try {
        const { save, dir } = openBackup(root, scope, entry.name);
        const target = originalTarget(root, slots, slot);
        Object.assign(row, { title: save.meta.title, savedUnixSeconds: save.meta.savedUnixSeconds,
          backedUpAt: Math.floor(fs.statSync(path.join(dir, 'manifest')).mtimeMs / 1000),
          currentTitle: target.previous?.title ?? '空槽', targetKey: destinationKey(target), error: target.error });
      } catch (err) { row.error = formatError(err); }
      rows.push(row);
    }
  }
  if (requestedName && !rows.length) throw Error('在当前存档目录的备份中找不到本次覆盖记录。');
  return { rows: rows.sort((a, b) => (b.backedUpAt || 0) - (a.backedUpAt || 0) || a.slot.localeCompare(b.slot)) };
}

function previewBackup(root, image, slots, args) {
  const { save } = openBackup(root, args.scope, args.name);
  const target = originalTarget(root, slots, save.meta.slot);
  if (target.error) throw Error(target.error);
  const read = saveReader(image, true);
  const result = { backup: read(save), current: null, currentTitle: target.previous?.title ?? '空槽',
    targetKey: destinationKey(target) };
  if (target.previous) {
    const current = load(target.previous.slotDir);
    if (current.meta.sha256 !== target.previous.hash) throw Error('当前槽位正在更新，请重新选择备份。');
    try { result.current = read(current); }
    catch (err) { result.currentError = formatError(err); }
  }
  const error = result.backup.inventoryError || result.current?.inventoryError || result.currentError;
  result.itemChanges = error ? null : differences(result.current?.stacks ?? [], result.backup.stacks);
  if (error) result.itemError = error;
  delete result.backup.stacks;
  if (result.current) delete result.current.stacks;
  return result;
}

function restore(root, image, slots, args) {
  const { save } = openBackup(root, args.scope, args.name);
  const slot = save.meta.slot;
  const resolveTarget = current => originalTarget(root, current, slot);
  const target = resolveTarget(slots);
  if (target.error) throw Error(target.error);
  if (args.expectedDestination !== destinationKey(target)) throw Error('待还原槽已更新，请重新打开备份列表核对。');
  const packed = encode(save);
  if (target.previous && encode(load(target.previous.slotDir)).equals(packed)) {
    return { slot, title: save.meta.title, path: target.previous.slotDir, alreadyRestored: true };
  }
  const candidate = { files: nativeFiles(save), verify(dir) {
    if (!encode(load(dir)).equals(packed)) throw Error('还原副本与原始备份不一致。');
    readSave(image, dir);
  } };
  return { slot, title: save.meta.title, ...publish(root, target, candidate, resolveTarget) };
}

function compatibility(root, image, slots, issues, args) {
  const checks = [];
  const add = (name, ok, detail) => checks.push({ name, ok, detail });
  try {
    const source = selectSlot(args, root, slots);
    const snapshot = load(source.slotDir);
    if (args.expectedSourceHash && snapshot.meta.sha256 !== args.expectedSourceHash) throw Error('来源已更新，请重试。');
    const template = source.slot === 'SARC0015' ? slots.find(s => manualName.test(s.slot)) : source;
    const base = fs.realpathSync(toolHome());
    stageFiles(base, source.slot, snapshot.version, nativeFiles(snapshot), ({ version }) => {
      const { wallets } = readSave(image, version);
      add('存档结构', true, source.slot + '「' + snapshot.meta.title + '」的副本已解码。');
      if (!template) throw Error('缺少手动档格式模板，请先在游戏中手动保存一次。');
      const donor = template === source ? version : template.slotDir;
      function probe(name, amounts) {
        try {
          const result = makeManualCopy(image, version, donor, template.slot, '兼容检查', amounts);
          stageFiles(base, template.slot, 'v1', result.files, ({ version: testDir }) => result.verify(testDir));
          add(name, true, result.changes.map(c => labels[c.account] + ' ' + c.before + ' → ' + c.after).join('，'));
        } catch (err) { add(name, false, formatError(err)); }
      }
      const combined = {};
      for (const [key, name] of Object.entries(labels)) {
        const item = wallets[key];
        if (!item.available || (item.max ?? 20000) < 1) { add(name, false, item.reason || '没有可测试的金额范围。'); continue; }
        combined[key] = item.cash < (item.max ?? 20000) ? item.cash + 1 : item.cash - 1;
        probe(name, { [key]: combined[key] });
      }
      if (Object.keys(combined).length === 3) probe('三项同时写入并回读', combined);
    });
  } catch (err) { add('存档结构', false, formatError(err)); }
  return { passed: checks.length === 5 && checks.every(c => c.ok), checks, issues };
}

function handle(command, args) {
  const givenRoot = args.root || findRoot();
  const image = args.image || findImage();
  if (!givenRoot) throw Error('请选择包含 SARC 槽位的存档根目录。');
  const root = fs.realpathSync(givenRoot);
  const issues = [], slots = listSlots(root, issues);
  if (command === 'list') {
    const pin = readPin(root), next = saveTarget(root, slots, pin);
    return { root, image, slots, issues, pin, next: {
      slot: next.slot, previousTitle: next.previous?.title, error: next.error, key: destinationKey(next),
      previousSavedUnixSeconds: next.previous?.savedUnixSeconds,
      needsReview: Boolean(pin && !next.error && slotStamp(next.previous) !== pin),
    } };
  }
  if (command === 'setTestSlot') {
    if (args.expectedPin !== readPin(root)) throw Error('固定设置已变化，请刷新后重试。');
    let pin = '';
    if (args.clear !== true) {
      const saved = selectSlot(args, root, slots);
      if (!manualName.test(saved.slot) || saved.hash !== args.expectedSourceHash) {
        throw Error('刚保存的手动档已变化，请重新生成测试档后固定。');
      }
      pin = slotStamp(saved);
    }
    writePin(root, pin);
    return { pin };
  }
  if (command === 'backups') return listBackups(root, slots, args.name);
  if (command === 'compatibility') return compatibility(root, image, slots, issues, args);
  if (!image || !fs.existsSync(image)) throw Error('找不到格式参考文件。请从工具目录选择 format-data\\ASAV-v2.bin。');
  if (command === 'previewBackup') return previewBackup(root, image, slots, args);
  if (command === 'restore') return restore(root, image, slots, args);
  const source = selectSlot(args, root, slots);
  if (command === 'compare') {
    const first = selectSlot({ slotDir: args.firstDir }, root, slots);
    if (first.hash !== args.firstHash || source.hash !== args.expectedSourceHash) {
      throw Error('所选存档已变化，请刷新列表后再对比。');
    }
    return compareSaves(image, first, source);
  }
  if (command === 'inspect') {
    if (args.expectedSourceHash && args.expectedSourceHash !== source.hash) throw Error('来源存档已更新。');
    return readSave(image, source.slotDir);
  }
  if (command !== 'create' && command !== 'createItem') throw Error('无法识别操作。');
  const items = requestedItems(args, command === 'createItem');
  const amounts = requestedAmounts(args, items.length > 0), projects = Object.keys(amounts);
  const pin = readPin(root), target = saveTarget(root, slots, pin);
  if (items.length && (!pin || args.expectedSourceHash !== source.hash)) {
    throw Error('物品测试需要固定手动槽和已对比的角色物品叠。请先核对来源与测试槽。');
  }
  if (target.error) throw Error(target.error);
  if ((args.expectedPin ?? '') !== pin ||
      ((pin || args.expectedDestination) && args.expectedDestination !== destinationKey(target)) ||
      (args.expectedSourceHash && args.expectedSourceHash !== source.hash)) {
    throw Error('来源或目标槽位已变更。请刷新后查看最新的保存位置。');
  }
  if (pin && slotStamp(target.previous) !== pin && args.reviewedDestination !== destinationKey(target)) {
    throw Error('固定测试槽已变化。请核对最新标题和时间后再写入。');
  }
  const manual = source.slot === 'SARC0015' ? slots.find(s => s.slot !== 'SARC0015') : source;
  if (!manual) throw Error('请先在游戏内保存一次手动档，作为新槽位的格式模板。');
  const labels = { jason: '杰森', lucia: '露西亚', checking: '活期' };
  const singleLabels = { jason: '杰森现金测试', lucia: '露西亚现金测试', checking: '共享活期测试' };
  const parts = Object.keys(labels).filter(k => Object.hasOwn(amounts, k)).map(k => labels[k] + amounts[k]);
  parts.push(...items.map(item => labels[item.actor] + item.name + item.quantity));
  let title;
  if (projects.length === 1 && !items.length) title = singleLabels[projects[0]] + ' ' + amounts[projects[0]];
  else if (items.length === 1 && !projects.length) title = labels[items[0].actor] + items[0].name + '测试 ' + items[0].quantity;
  else title = (items.length ? (projects.length ? '资金与物品测试 ' : '背包测试 ') : '资金测试 ') + parts.join(' / ');
  const candidate = makeManualCopy(image, source.slotDir, manual.slotDir, target.slot, title, amounts, items);
  const saved = publish(root, target, candidate, current => {
    if (source.hash !== candidate.sourceHash || !current.some(s => s.slotDir === source.slotDir && s.hash === source.hash)) {
      throw Error('来源存档已更新。请刷新后重新读取。');
    }
    if (readPin(root) !== pin) throw Error('固定设置在保存期间已变化，请刷新后重试。');
    return saveTarget(root, current, pin);
  });
  const result = { slot: target.slot, title, ...saved, hash: candidate.hash, changes: candidate.changes };
  if (pin) {
    try { writePin(root, slotStamp({ slot: target.slot, slotDir: saved.path, hash: candidate.hash })); }
    catch (err) { result.pinWarning = '本次存档已写入，固定记录更新失败。下次保存时请重新核对。' + err.message; }
  }
  if (projects.length === 1 && !items.length) Object.assign(result, { before: candidate.changes[0].before, after: amounts[projects[0]] });
  return result;
}

try {
  const request = JSON.parse(fs.readFileSync(0, 'utf8').replace(/^\uFEFF/,''));
  const result = handle(request.command, request.args || {});
  process.stdout.write(JSON.stringify({ ok: true, result }));
} catch (err) {
  process.stdout.write(JSON.stringify({ ok: false, error: formatError(err) }));
}
