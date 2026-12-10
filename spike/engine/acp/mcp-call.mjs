// Calls in-client module tools through pilot-chat-bridge and prints the results.
// Usage: node mcp-call.mjs <tool|method> '<json args>' [<tool> '<json>' ...]   (method names contain '/', e.g. spike/create_test_object)
import { spawn } from 'node:child_process';
import { inclientConnection, BRIDGE, redact } from './secret.mjs';

const conn = inclientConnection();
const child = spawn(BRIDGE, [], { env: { ...process.env, PILOT_CHAT_PIPE: conn.pipe, PILOT_CHAT_SECRET: conn.secret } });
const waiting = new Map();
let buf = '', next = 1;
child.stdout.on('data', d => {
  buf += d;
  let i;
  while ((i = buf.indexOf('\n')) >= 0) {
    const m = JSON.parse(buf.slice(0, i)); buf = buf.slice(i + 1);
    waiting.get(m.id)?.(m); waiting.delete(m.id);
  }
});
child.stderr.on('data', d => process.stderr.write(redact(d)));
const request = (method, params) => new Promise(resolve => {
  const id = next++;
  waiting.set(id, resolve);
  child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
});

await request('initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'mcp-call', version: '0' } });
const args = process.argv.slice(2);
for (let k = 0; k < args.length; k += 2) {
  const name = args[k], params = JSON.parse(args[k + 1] || '{}');
  const t0 = performance.now();
  const r = name.includes('/') ? await request(name, params) : await request('tools/call', { name, arguments: params });
  const ms = Math.round(performance.now() - t0);
  const text = r.result?.content?.[0]?.text;
  console.log(redact(`== ${name} ${ms} ms${r.result?.isError ? ' isError' : ''}\n${text ?? JSON.stringify(r.result ?? r.error, null, 1)}`));
}
child.stdin.end();
