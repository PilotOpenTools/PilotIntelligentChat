// What the agent side sees when the Pilot client closes mid-session.
// Opens a bridge session, leaves a set_attribute waiting for confirmation, asks the client (my own PID) to close,
// then calls whoami again. Usage: node close-test.mjs <clientPid> <testObjectId>
import { spawn, execFileSync } from 'node:child_process';
import fs from 'node:fs';
import { inclientConnection, BRIDGE, redact } from './secret.mjs';

const [pid, objectId] = process.argv.slice(2);
const conn = inclientConnection();
const t0 = performance.now();
const at = () => Math.round(performance.now() - t0);
const events = [];
const child = spawn(BRIDGE, [], { env: { ...process.env, PILOT_CHAT_PIPE: conn.pipe, PILOT_CHAT_SECRET: conn.secret } });
const waiting = new Map();
let buf = '', next = 1, stderr = '';
child.stdout.on('data', d => {
  buf += d;
  let i;
  while ((i = buf.indexOf('\n')) >= 0) {
    const m = JSON.parse(buf.slice(0, i)); buf = buf.slice(i + 1);
    waiting.get(m.id)?.(m); waiting.delete(m.id);
  }
});
child.stderr.on('data', d => { stderr += d; });
child.on('exit', code => events.push({ ms: at(), bridgeExit: code }));
const request = (method, params) => new Promise(resolve => {
  const id = next++;
  waiting.set(id, m => resolve({ ms: at(), id, result: m.result, error: m.error }));
  child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
});
const call = (name, args) => request('tools/call', { name, arguments: args });

await request('initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'close-test', version: '0' } });
events.push({ step: 'whoami before', ...(await call('whoami', {})) });
const pending = call('set_attribute', { id: objectId, attribute: 'name', value: 'PilotChat spike test (не должно примениться)' });
await new Promise(r => setTimeout(r, 1500));
events.push({ ms: at(), step: 'CloseMainWindow', ok: execFileSync('powershell', ['-NoProfile', '-Command', `(Get-Process -Id ${pid}).CloseMainWindow()`], { encoding: 'utf8' }).trim() });
events.push({ step: 'pending set_attribute', ...(await Promise.race([pending, new Promise(r => setTimeout(() => r({ ms: at(), timeout: true }), 60000))])) });
let exited = false;
for (let i = 0; i < 30 && !exited; i++) {
  await new Promise(r => setTimeout(r, 1000));
  exited = !execFileSync('powershell', ['-NoProfile', '-Command', `[bool](Get-Process -Id ${pid} -ErrorAction SilentlyContinue)`], { encoding: 'utf8' }).includes('True');
}
events.push({ ms: at(), step: 'client process exited', exited });
events.push({ step: 'whoami after', ...(await Promise.race([call('whoami', {}), new Promise(r => setTimeout(() => r({ ms: at(), timeout: true }), 10000))])) });
events.push({ step: 'tools/list after', ...(await Promise.race([request('tools/list', {}), new Promise(r => setTimeout(() => r({ ms: at(), timeout: true }), 10000))])) });
child.stdin.end();
await new Promise(r => setTimeout(r, 1500));
const out = { at: new Date().toISOString(), events, bridgeStderr: stderr, connectionFileLeft: fs.existsSync('C:/Users/user/pilot-spike/inclient/run/connection.json') };
fs.writeFileSync('C:/Users/user/pilot-spike/out/inclient/close-test.json', redact(JSON.stringify(out, null, 1)));
console.log(redact(JSON.stringify(out, null, 1)).slice(0, 5000));
