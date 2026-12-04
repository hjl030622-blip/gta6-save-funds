'use strict';

const assert = require('node:assert/strict');
const { parseDocument } = require('./vendor-story/vendor/jsav-document.cjs');

const whitespace = b => b === 9 || b === 10 || b === 13 || b === 32;

function spaceEnd(data, pos) {
  while (whitespace(data[pos])) pos++;
  return pos;
}

function stringEnd(data, pos) {
  for (let i = pos + 1; i < data.length; i++) {
    if (data[i] === 92) i++;
    else if (data[i] === 34) return i + 1;
  }
  throw Error('JSAV 字符串未结束。');
}

// parseDocument has already checked JSON syntax. Skip an entire value in the
// original UTF-8 buffer so large integer tokens never pass through Number.
function valueEnd(data, pos) {
  if (data[pos] === 34) return stringEnd(data, pos);
  if (data[pos] === 91 || data[pos] === 123) {
    let depth = 0;
    for (let i = pos; i < data.length; i++) {
      const b = data[i];
      if (b === 34) i = stringEnd(data, i) - 1;
      else if (b === 91 || b === 123) depth++;
      else if ((b === 93 || b === 125) && --depth === 0) return i + 1;
    }
    throw Error('JSAV 容器未结束。');
  }
  while (pos < data.length && !whitespace(data[pos]) &&
    data[pos] !== 44 && data[pos] !== 93 && data[pos] !== 125) pos++;
  return pos;
}

function childStart(data, pos, key) {
  const object = data[pos] === 123;
  assert(object ? typeof key === 'string' : data[pos] === 91 && Number.isSafeInteger(key) && key >= 0,
    'JSAV 路径类型不匹配。');
  let i = spaceEnd(data, pos + 1);
  for (let index = 0; i < data.length && data[i] !== 125 && data[i] !== 93; index++) {
    let name = index;
    if (object) {
      assert.equal(data[i], 34);
      const end = stringEnd(data, i);
      name = JSON.parse(data.toString('utf8', i, end));
      i = spaceEnd(data, end);
      assert.equal(data[i], 58);
      i = spaceEnd(data, i + 1);
    }
    if (name === key) return i;
    i = spaceEnd(data, valueEnd(data, i));
    if (data[i] !== 44) break;
    i = spaceEnd(data, i + 1);
  }
  throw Error('未找到目标 JSAV 路径。');
}

function appendValues(doc, appends) {
  if (!appends.length) return Buffer.from(doc.data);
  const grouped = new Map();
  for (const {path, token} of appends) {
    assert(Array.isArray(path) && path.length && typeof token === 'string' &&
      /^(?:true|false|-?(?:0|[1-9]\d*))$/.test(token), '只支持追加整数或布尔值。');
    const key = JSON.stringify(path);
    if (!grouped.has(key)) grouped.set(key, { path, tokens: [] });
    grouped.get(key).tokens.push(token);
  }
  const edits = Array.from(grouped.values(), ({ path, tokens }) => {
    let pos = spaceEnd(doc.data, doc.start);
    let old = doc.root;
    for (let i = 0; i < path.length; i++) {
      assert(!doc.duplicates.has(JSON.stringify(path.slice(0, i + 1))), 'JSAV 路径有重复键。');
      pos = childStart(doc.data, pos, path[i]);
      old = old[path[i]];
    }
    assert(Array.isArray(old) && doc.data[pos] === 91, 'JSAV 追加目标必须是数组。');
    const at = valueEnd(doc.data, pos) - 1;
    const bytes = Buffer.from((old.length ? ',' : '') + tokens.join(','), 'ascii');
    return { path, tokens, oldLength: old.length, at, bytes };
  }).sort((a, b) => a.at - b.at);

  const chunks = [];
  let last = 0;
  for (const edit of edits) {
    chunks.push(doc.data.subarray(last, edit.at), edit.bytes);
    last = edit.at;
  }
  chunks.push(doc.data.subarray(last, doc.end));
  const raw = Buffer.concat(chunks);
  const out = Buffer.alloc(Math.ceil((raw.length + 2) / 16) * 16);
  raw.copy(out);
  for (const entry of doc.entries) {
    let start = entry.start;
    let size = entry.size;
    for (const { at, bytes } of edits) {
      if (at < entry.start) start += bytes.length;
      else if (at < entry.start + entry.size) size += bytes.length;
    }
    out.writeUInt32LE(start, entry.at + 12);
    out.writeUInt32LE(size, entry.at + 16);
  }
  const checked = parseDocument(out);
  for (const { path, tokens, oldLength } of edits) {
    const updated = path.reduce((obj, key) => obj[key], checked.root);
    assert.equal(updated.length, oldLength + tokens.length);
    for (const [i, token] of tokens.entries()) {
      const index = oldLength + i;
      if (token === 'true' || token === 'false') assert.equal(updated[index], token === 'true');
      else assert.equal(checked.numbers.get(JSON.stringify([...path, index]))?.token, token);
    }
  }
  return out;
}

module.exports = { appendValues };
