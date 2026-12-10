// Minimal ACP client (JSON-RPC 2.0, one JSON object per line over stdio) for the spike.
// Usage: node acp-client.mjs <scenario.json>
// Scenario fields:
//   name, agent: "opencode" | "goose" | "goose-acp", prompts: [text...], model (optional config value),
//   permission: "allow-read-reject-write" | "reject-all" | "allow-all", cancelAfterMs (optional),
//   cancelOnFirstTool (optional), pilotDb (url), handshakeOnly (bool), passPilot (default true)
// Pilot credentials go ONLY into session/new mcpServers[].env; the agent process env has no PILOT_* vars.
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import { pilotCreds, redact, containsSecret, inclientConnection, BRIDGE } from './secret.mjs';

const ROOT = 'C:/Users/user/pilot-spike';
const sc = JSON.parse(fs.readFileSync(process.argv[2], 'utf8'));
const runId = `${sc.name}-${new Date().toISOString().replace(/[:.]/g, '-')}`;
const logPath = `${ROOT}/out/runs/${runId}.jsonl`;
fs.mkdirSync(`${ROOT}/out/runs`, { recursive: true });
const WRITE_TOOLS = new Set(JSON.parse(fs.readFileSync(`${ROOT}/scripts/write-tools.json`, 'utf8')));
WRITE_TOOLS.add('set_attribute');

const baseEnv = { ...process.env };
for (const k of Object.keys(baseEnv)) if (/^PILOT_/i.test(k)) delete baseEnv[k];
baseEnv.TEMP = baseEnv.TMP = `${ROOT}/tmp`;

const AGENTS = {
  opencode: {
    cmd: `${ROOT}/opencode/opencode.exe`, args: ['acp'],
    env: {
      XDG_CONFIG_HOME: `${ROOT}/oc-home/config`, XDG_DATA_HOME: `${ROOT}/oc-home/data`,
      XDG_CACHE_HOME: `${ROOT}/oc-home/cache`, XDG_STATE_HOME: `${ROOT}/oc-home/state`,
      OPENCODE_DISABLE_AUTOUPDATE: '1', OPENCODE_DISABLE_CLAUDE_CODE: '1', OPENCODE_DISABLE_CLAUDE_CODE_PROMPT: '1',
      OPENCODE_DISABLE_PROJECT_CONFIG: '1',
      // keep ~/.agents/skills, ~/.claude/* and other home-based discovery out of the Pilot agent
      USERPROFILE: `${ROOT}/oc-home/home`, HOME: `${ROOT}/oc-home/home`,
    },
  },
  goose: { cmd: `${ROOT}/goose/goose-package/goose.exe`, args: ['acp'], env: {} },
  'goose-acp': { cmd: `${ROOT}/goose-acp/goose-acp.exe`, args: [], env: {} },
};
const a = AGENTS[sc.agent];
const env = { ...baseEnv, ...a.env, ...(sc.agentEnv || {}) };
if (sc.agentArgs) a.args = sc.agentArgs;

const log = (dir, obj) => fs.appendFileSync(logPath, redact(JSON.stringify({ t: Math.round(performance.now() - T0), dir, ...obj })) + '\n');
const T0 = performance.now();
const proxyIndex = sc.proxyLabel ? `${ROOT}/out/llm/${sc.proxyLabel}/index.jsonl` : null;
const readProxy = () => proxyIndex && fs.existsSync(proxyIndex) ? fs.readFileSync(proxyIndex, 'utf8').trim().split('\n').filter(Boolean) : [];
const proxyStart = readProxy().length;
const child = spawn(a.cmd, a.args, { env, cwd: `${ROOT}/work`, stdio: ['pipe', 'pipe', 'pipe'] });
let stderr = '';
child.stderr.on('data', d => { stderr += d; });
child.on('exit', (code, sig) => log('exit', { code, sig }));

const pending = new Map();
let nextId = 1, buf = '';
const sum = { run: runId, agent: sc.agent, toolCalls: [], permissionRequests: [], updatesByKind: {}, text: '', thought: '' };
let toolSeen = false, sessionId = null;

function send(obj) { const line = JSON.stringify(obj); log('out', { msg: obj }); child.stdin.write(line + '\n'); }
function request(method, params, timeoutMs = 600000) {
  const id = nextId++;
  send({ jsonrpc: '2.0', id, method, params });
  return new Promise((res, rej) => {
    pending.set(id, { res, rej });
    setTimeout(() => { if (pending.has(id)) { pending.delete(id); rej(new Error(`timeout ${method}`)); } }, timeoutMs);
  });
}
const notify = (method, params) => send({ jsonrpc: '2.0', method, params });

function decidePermission(p) {
  const title = p.toolCall?.title || p.toolCall?.rawInput?.tool || '';
  const isWrite = [...WRITE_TOOLS].some(w => title.includes(w) || JSON.stringify(p.toolCall || {}).includes(`"${w}"`) || JSON.stringify(p.toolCall || {}).includes(`_${w}`));
  const pick = kind => p.options.find(o => o.kind === kind)?.optionId;
  let optionId;
  if (sc.permission === 'allow-all') optionId = pick('allow_once');
  else if (sc.permission === 'reject-all') optionId = pick('reject_once');
  else optionId = isWrite ? pick('reject_once') : pick('allow_once');
  sum.permissionRequests.push({ title, isWrite, options: p.options.map(o => `${o.optionId}:${o.kind}`), chose: optionId });
  return optionId ? { outcome: { outcome: 'selected', optionId } } : { outcome: { outcome: 'cancelled' } };
}

function onAgentRequest(msg) {
  if (msg.method === 'session/request_permission') {
    send({ jsonrpc: '2.0', id: msg.id, result: decidePermission(msg.params) });
  } else {
    send({ jsonrpc: '2.0', id: msg.id, error: { code: -32601, message: `client does not support ${msg.method}` } });
  }
}
function onUpdate(u) {
  const k = u.sessionUpdate;
  sum.updatesByKind[k] = (sum.updatesByKind[k] || 0) + 1;
  if (k === 'agent_message_chunk' && u.content?.type === 'text') sum.text += u.content.text;
  if (k === 'agent_thought_chunk' && u.content?.type === 'text') sum.thought += u.content.text;
  if (k === 'usage_update') sum.lastUsageUpdate = u;
  if (k === 'tool_call') {
    sum.toolCalls.push({ t: Math.round(performance.now() - T0), id: u.toolCallId, title: u.title, kind: u.kind, status: u.status, rawInput: u.rawInput });
    if (sc.cancelOnFirstTool && !toolSeen) { toolSeen = true; setTimeout(() => notify('session/cancel', { sessionId }), sc.cancelOnFirstToolDelayMs || 0); }
    toolSeen = true;
  }
  if (k === 'tool_call_update') {
    const tc = sum.toolCalls.find(x => x.id === u.toolCallId);
    if (tc) {
      if (u.status) tc.status = u.status;
      if (u.title) tc.title = u.title;
      if (u.rawInput) tc.rawInput = u.rawInput;
      if (u.status === 'completed' || u.status === 'failed') {
        tc.tEnd = Math.round(performance.now() - T0);
        const out = JSON.stringify(u.content ?? u.rawOutput ?? '');
        tc.outputBytes = Buffer.byteLength(out);
        tc.outputPreview = out.slice(0, 300);
      }
    }
  }
}

child.stdout.on('data', d => {
  buf += d;
  let i;
  while ((i = buf.indexOf('\n')) >= 0) {
    const line = buf.slice(0, i).trim(); buf = buf.slice(i + 1);
    if (!line) continue;
    let msg;
    try { msg = JSON.parse(line); } catch { log('in-nonjson', { line }); continue; }
    log('in', { msg });
    if (msg.id !== undefined && msg.method === undefined) {
      const p = pending.get(msg.id);
      if (p) { pending.delete(msg.id); msg.error ? p.rej(Object.assign(new Error(msg.error.message), { rpc: msg.error })) : p.res(msg.result); }
    } else if (msg.id !== undefined) onAgentRequest(msg);
    else if (msg.method === 'session/update') onUpdate(msg.params.update);
    else log('in-notification', { method: msg.method });
  }
});

function pilotServer() {
  if (sc.mcp === 'inclient') {
    // In-client module: the agent gets only the bridge, the pipe name and this run's secret; no Pilot login at all.
    const conn = inclientConnection();
    return { name: 'pilot', command: BRIDGE, args: [], env: [{ name: 'PILOT_CHAT_PIPE', value: conn.pipe }, { name: 'PILOT_CHAT_SECRET', value: conn.secret }] };
  }
  const c = pilotCreds();
  if (!c && !sc.allowNoCreds) throw new Error('PILOT_SPIKE_LOGIN/PILOT_SPIKE_PASSWORD are not set');
  const e = [
    { name: 'PILOT_SERVER_URL', value: sc.pilotDb || 'http://localhost:5545/pilot-ice_ru' },
    { name: 'PILOT_READONLY', value: 'true' }, { name: 'TEMP', value: `${ROOT}/tmp` }, { name: 'TMP', value: `${ROOT}/tmp` },
  ];
  if (c) e.push({ name: 'PILOT_LOGIN', value: c.login }, { name: 'PILOT_PASSWORD', value: c.password });
  else if (sc.fakePassword) e.push({ name: 'PILOT_LOGIN', value: 'spike-fake' }, { name: 'PILOT_PASSWORD', value: sc.fakePassword });
  if (sc.licenseType) e.push({ name: 'PILOT_LICENSE_TYPE', value: String(sc.licenseType) });
  return { name: 'pilot', command: `${ROOT}/pilotmcp/PilotMCP.exe`, args: [], env: e };
}

try {
  const tInit = performance.now();
  sum.initialize = await request('initialize', {
    protocolVersion: 1,
    clientCapabilities: { fs: { readTextFile: false, writeTextFile: false }, terminal: false },
    clientInfo: { name: 'pilot-spike-client', version: '0.1.0' },
  }, 120000);
  sum.msInitialize = Math.round(performance.now() - tInit);

  const tNew = performance.now();
  const mcpServers = sc.passPilot === false ? [] : [pilotServer()];
  const ns = await request('session/new', { cwd: `${ROOT}/work`.replace(/\//g, '\\'), mcpServers }, 180000);
  sum.msSessionNew = Math.round(performance.now() - tNew);
  sessionId = ns.sessionId;
  sum.sessionNew = ns;

  if (sc.model) {
    const opt = await request('session/set_config_option', { sessionId, configId: 'model', value: sc.model }).catch(e => ({ error: e.message, rpc: e.rpc }));
    sum.setModel = opt.error ? opt : 'ok';
  }
  if (sc.setModelMethod === 'session/set_model' && sc.model) {
    sum.setModel2 = await request('session/set_model', { sessionId, modelId: sc.model }).catch(e => ({ error: e.message, rpc: e.rpc }));
  }

  if (!sc.handshakeOnly) {
    sum.prompts = [];
    for (const text of sc.prompts) {
      const tp = performance.now();
      if (sc.cancelAfterMs) setTimeout(() => notify('session/cancel', { sessionId }), sc.cancelAfterMs);
      const r = await request('session/prompt', { sessionId, prompt: [{ type: 'text', text }] })
        .catch(e => ({ error: e.message, rpc: e.rpc }));
      sum.prompts.push({ text, ms: Math.round(performance.now() - tp), result: r });
    }
  }
} catch (e) {
  sum.error = { message: e.message, rpc: e.rpc };
}

try {
  // memory of the agent process tree (agent + spawned MCP servers) right before shutdown
  const { execFileSync } = await import('node:child_process');
  const ps = `$all=Get-CimInstance Win32_Process; function T($p){ $all | ? { $_.ParentProcessId -eq $p } | % { $_; T $_.ProcessId } }; @(Get-CimInstance Win32_Process -Filter "ProcessId=${child.pid}") + @(T ${child.pid}) | % { '{0}|{1}|{2}' -f $_.Name,$_.ProcessId,[math]::Round($_.WorkingSetSize/1MB) }`;
  sum.processTree = execFileSync('powershell', ['-NoProfile', '-Command', ps], { encoding: 'utf8' }).trim().split(/\r?\n/);
} catch (e) { sum.processTree = `failed: ${e.message.slice(0, 200)}`; }
child.stdin.end();
await new Promise(r => { const t = setTimeout(() => { child.kill(); r(); }, 8000); child.on('exit', () => { clearTimeout(t); r(); }); });
sum.msTotal = Math.round(performance.now() - T0);
if (proxyIndex) { await new Promise(r => setTimeout(r, 500)); sum.modelRequests = readProxy().slice(proxyStart).map(l => { const o = JSON.parse(l); delete o.headerNames; return o; }); }
sum.stderrTail = redact(stderr).slice(-3000);
sum.stderrHadSecret = containsSecret(stderr);
fs.writeFileSync(`${ROOT}/out/runs/${runId}.summary.json`, redact(JSON.stringify(sum, null, 2)));
console.log(redact(JSON.stringify({ ...sum, initialize: undefined, sessionNew: sum.sessionNew ? { sessionId: sum.sessionNew.sessionId, keys: Object.keys(sum.sessionNew) } : undefined }, null, 2)).slice(0, 12000));
console.log('log:', logPath);
process.exit(0);
