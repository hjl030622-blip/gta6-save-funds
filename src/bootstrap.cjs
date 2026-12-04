'use strict';

const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const zlib = require('node:zlib');
const { commit, files } = require('./reader-files.json');

function check(name, bytes) {
  if (crypto.createHash('sha256').update(bytes).digest('hex') !== files[name]) throw Error('读取组件校验失败：' + name);
  return bytes;
}

function applyLocalEdits(name, bytes) {
  if (name === 'lib/story.cjs') return Buffer.from(bytes.toString('utf8')
    .replace('plain.length-doc.end<16', 'plain.length-doc.end<=17')
    .replace('  const plain=Buffer.alloc(Math.ceil(source.end/16)*16)',
      '  // Game-written JSAVs reserve at least two zero bytes before alignment.\n  const plain=Buffer.alloc(Math.ceil((source.end+2)/16)*16)'));
  if (name === 'vendor/jsav-document.cjs') return Buffer.from(bytes.toString('utf8')
    .replace('patchNumbers(doc,changes){', 'patchNumbers(doc,changes,signedField=()=>false){')
    .replace("||value<0)throw new Error('Only nonnegative safe integers are editable')",
      "||(value<0&&(!signedField(path)||value< -2147483648)))throw new Error('Numeric value outside the supported range')")
    .replace(/\r?\n/g, '\r\n'));
  return bytes;
}

async function prepareReader() {
  const runtime = path.join(__dirname, 'vendor-story');
  if (fs.existsSync(runtime)) return;
  const home = path.resolve(process.env.GTA6_CASH_HOME);
  const store = path.parse(home).root.toUpperCase() === 'D:\\' ? home : 'D:\\Codex输出\\gtapc\\双角色现金工具';
  const cache = path.join(store, 'format-reader.json.gz');
  const names = Object.keys(files), parts = {};
  try {
    for (const name of names) parts[name] = check(name, fs.readFileSync(path.join(home, 'src', 'vendor-story', name)));
  } catch {
    try {
      const cached = JSON.parse(zlib.gunzipSync(fs.readFileSync(cache), { maxOutputLength: 8 * 1024 * 1024 }));
      for (const name of names) parts[name] = check(name, Buffer.from(cached[name], 'base64'));
    } catch {
      const queue = names.slice();
      async function download() {
        while (queue.length) {
          const name = queue.shift();
          const response = await fetch('https://raw.githubusercontent.com/Cuebert/gta6-save-editor/' + commit + '/' + name,
            { signal: AbortSignal.timeout(20000) });
          if (!response.ok) throw Error('无法下载读取组件 ' + name + '（HTTP ' + response.status + '）。');
          parts[name] = check(name, applyLocalEdits(name, Buffer.from(await response.arrayBuffer())));
        }
      }
      await Promise.all(Array.from({ length: 4 }, download));
      fs.mkdirSync(store, { recursive: true });
      const pending = cache + '.' + crypto.randomUUID();
      try {
        const entries = Object.fromEntries(names.map(n => [n, parts[n].toString('base64')]));
        fs.writeFileSync(pending, zlib.gzipSync(JSON.stringify(entries)), { flag: 'wx', flush: true });
        fs.renameSync(pending, cache);
      } finally { fs.rmSync(pending, { force: true }); }
    }
  }
  const stage = fs.mkdtempSync(path.join(__dirname, '.reader-'));
  try {
    for (const name of names) {
      const dest = path.join(stage, name);
      fs.mkdirSync(path.dirname(dest), { recursive: true });
      fs.writeFileSync(dest, parts[name]);
    }
    try { fs.renameSync(stage, runtime); } catch (err) { if (!fs.existsSync(runtime)) throw err; }
  } finally { fs.rmSync(stage, { recursive: true, force: true }); }
}

prepareReader().then(() => require('./worker.cjs')).catch(err => {
  process.stdout.write(JSON.stringify({ ok: false, error: '读取组件准备失败。' + String(err.message || err) }));
});
