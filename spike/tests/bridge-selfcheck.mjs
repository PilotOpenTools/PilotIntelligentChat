// Self-check of pilot-chat-bridge against a fake module pipe: handshake, pass-through, and error replies after the pipe closes.
import net from 'node:net';
import { spawn } from 'node:child_process';
import assert from 'node:assert/strict';

const pipeName = 'pilotchat-selfcheck-' + process.pid;
const secret = 'ab'.repeat(32);
let conn;
const server = net.createServer(c => {
  conn = c;
  let buf = '', hello = false;
  c.on('data', d => {
    buf += d;
    let i;
    while ((i = buf.indexOf('\n')) >= 0) {
      const line = buf.slice(0, i); buf = buf.slice(i + 1);
      const m = JSON.parse(line);
      if (!hello) { hello = true; c.write(JSON.stringify({ ok: m.secret === secret }) + '\n'); continue; }
      if (m.method === 'hang') continue;                       // left pending on purpose
      c.write(JSON.stringify({ jsonrpc: '2.0', id: m.id, result: { echo: m.method } }) + '\n');
    }
  });
}).listen('\\\\.\\pipe\\' + pipeName);

const bridge = spawn(process.argv[2], [], { env: { ...process.env, PILOT_CHAT_PIPE: pipeName, PILOT_CHAT_SECRET: secret } });
const out = [];
let obuf = '';
bridge.stdout.on('data', d => { obuf += d; let i; while ((i = obuf.indexOf('\n')) >= 0) { out.push(JSON.parse(obuf.slice(0, i))); obuf = obuf.slice(i + 1); } });
const send = m => bridge.stdin.write(JSON.stringify(m) + '\n');
const wait = ms => new Promise(r => setTimeout(r, ms));

await wait(800);
send({ jsonrpc: '2.0', id: 1, method: 'ping' });
send({ jsonrpc: '2.0', id: 'x', method: 'hang' });
await wait(500);
assert.deepEqual(out.find(m => m.id === 1)?.result, { echo: 'ping' }, 'pass-through');
conn.destroy(); server.close();                               // client "closes"
await wait(500);
assert.equal(out.find(m => m.id === 'x')?.error?.code, -32001, 'pending request gets error after pipe loss');
send({ jsonrpc: '2.0', id: 2, method: 'tools/list' });
await wait(500);
assert.equal(out.find(m => m.id === 2)?.error?.code, -32001, 'new request gets error after pipe loss');
assert.equal(bridge.exitCode, null, 'bridge keeps running');
bridge.stdin.end();
await wait(500);
console.log('bridge self-check passed; exit code after stdin EOF:', bridge.exitCode);
