// Direct MCP probe of the in-client module through pilot-chat-bridge (no agent, no model).
// Usage: node probe-inclient.mjs [searchWord ...]
// Measures tools/list size and tokens, per-tool latency, the thread probe and two simultaneous sessions.
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import { createRequire } from 'node:module';
import { inclientConnection, BRIDGE, redact } from './secret.mjs';

const { encode } = createRequire(import.meta.url)('../tools/node_modules/gpt-tokenizer/cjs/encoding/o200k_base.js');
const ROOT = 'C:/Users/user/pilot-spike';
const ROOT_ID = '00000001-0001-0001-0001-000000000001';
const words = process.argv.slice(2).length ? process.argv.slice(2) : ['проект', 'документ', 'договор', 'чертеж', 'папка'];
const conn = inclientConnection();

function startBridge() {
  const child = spawn(BRIDGE, [], { env: { ...process.env, PILOT_CHAT_PIPE: conn.pipe, PILOT_CHAT_SECRET: conn.secret } });
  const waiting = new Map();
  let buf = '', next = 1, stderr = '';
  child.stdout.on('data', d => {
    buf += d;
    let i;
    while ((i = buf.indexOf('\n')) >= 0) {
      const line = buf.slice(0, i); buf = buf.slice(i + 1);
      const m = JSON.parse(line);
      waiting.get(m.id)?.({ m, bytes: Buffer.byteLength(line) });
      waiting.delete(m.id);
    }
  });
  child.stderr.on('data', d => { stderr += d; });
  const request = (method, params = {}, timeout = 60000) => new Promise((resolve, reject) => {
    const id = next++;
    const t0 = performance.now();
    const timer = setTimeout(() => { waiting.delete(id); reject(new Error(`timeout ${method}`)); }, timeout);
    waiting.set(id, ({ m, bytes }) => { clearTimeout(timer); resolve({ ms: Math.round(performance.now() - t0), bytes, ...m }); });
    child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
  });
  const close = () => new Promise(r => { child.on('exit', r); child.stdin.end(); setTimeout(() => { child.kill(); r(); }, 3000); });
  return { request, close, stderr: () => stderr };
}

const call = async (b, name, args = {}) => {
  const r = await b.request('tools/call', { name, arguments: args });
  const text = r.result?.content?.[0]?.text ?? '';
  let json = null;
  try { json = JSON.parse(text); } catch { /* tool error text */ }
  return { ms: r.ms, bytes: Buffer.byteLength(text), tokens: encode(text).length, isError: !!r.result?.isError, error: r.error, json, text: r.result?.isError ? text : undefined };
};
const stats = xs => { const s = [...xs].sort((a, b) => a - b); return { n: s.length, min: s[0], p50: s[Math.floor(s.length / 2)], max: s[s.length - 1] }; };

const out = { at: new Date().toISOString() };
const tStart = performance.now();
const b = startBridge();
const init = await b.request('initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'probe-inclient', version: '0' } });
out.initialize = { ms: Math.round(performance.now() - tStart), rpcMs: init.ms, server: init.result?.serverInfo, protocolVersion: init.result?.protocolVersion };
const list = await b.request('tools/list');
const tools = list.result.tools;
const toolsJson = JSON.stringify(tools);
out.toolsList = {
  ms: list.ms, responseBytes: list.bytes, count: tools.length, toolsBytes: Buffer.byteLength(toolsJson), toolsTokens_o200k: encode(toolsJson).length,
  perTool: tools.map(t => ({ name: t.name, tokens: encode(JSON.stringify(t)).length })),
};
const avg = out.toolsList.toolsTokens_o200k / tools.length;
out.toolsList.extrapolation = { avgTokensPerTool: Math.round(avg), for25: Math.round(avg * 25), for40: Math.round(avg * 40), pilotMcp125: 21150 };

const who = []; for (let i = 0; i < 10; i++) who.push(await call(b, 'whoami'));
out.whoami = { latency: stats(who.map(x => x.ms)), sample: who[0].json, error: who[0].text };
out.selection = await call(b, 'get_selection');

out.search = [];
let found = null;
for (const q of words) {
  const r = await call(b, 'search_objects', { query: q, max: 20 });
  out.search.push({ query: q, ms: r.ms, tokens: r.tokens, total: r.json?.total, kind: r.json?.kind, count: r.json?.items?.length, error: r.text });
  if (!found && r.json?.items?.length) found = r.json.items[0];
}
out.rootChildren = await call(b, 'get_children', { id: ROOT_ID, max: 50 });
const target = found?.id ?? out.rootChildren.json?.items?.[0]?.id;
if (target) {
  const objs = []; for (let i = 0; i < 5; i++) objs.push(await call(b, 'get_object', { id: target }));
  out.getObject = { id: target, latency: stats(objs.map(x => x.ms)), tokens: objs[0].tokens, sample: objs[0].json, error: objs[0].text };
  out.getPath = await call(b, 'get_path', { id: target });
  const typeName = objs[0].json?.type;
  if (typeName) out.getType = await call(b, 'get_type', { name: typeName });
}
out.threadProbe = (await b.request('spike/thread_probe')).result;

// Two chat sessions at once: two bridges, interleaved calls.
const b2 = startBridge();
await b2.request('initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'probe-inclient-2', version: '0' } });
const t2 = performance.now();
const par = await Promise.all([
  call(b, 'search_objects', { query: words[0] }), call(b2, 'search_objects', { query: words[0] }),
  call(b, 'whoami'), call(b2, 'whoami'),
]);
out.twoSessions = { wallMs: Math.round(performance.now() - t2), calls: par.map(p => ({ ms: p.ms, ok: !p.isError && !p.error, error: p.text || p.error })) };
await b2.close();
await b.close();
out.bridgeStderr = b.stderr();

fs.mkdirSync(`${ROOT}/out/inclient`, { recursive: true });
const file = `${ROOT}/out/inclient/probe-${out.at.replace(/[:.]/g, '-')}.json`;
fs.writeFileSync(file, redact(JSON.stringify(out, null, 1)));
console.log(redact(JSON.stringify({ ...out, getObject: out.getObject && { ...out.getObject, sample: undefined }, rootChildren: { ms: out.rootChildren.ms, tokens: out.rootChildren.tokens, total: out.rootChildren.json?.total, error: out.rootChildren.text } }, null, 1)).slice(0, 9000));
console.log('saved', file);
