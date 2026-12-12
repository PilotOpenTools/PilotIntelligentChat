// Prints a compact view of the newest run summary whose name starts with the given prefix.
import fs from 'node:fs';
const dir = 'C:/Users/user/pilot-spike/out/runs';
const prefix = process.argv[2];
const f = fs.readdirSync(dir).filter(n => n.startsWith(prefix) && n.endsWith('.summary.json')).sort().pop();
const o = JSON.parse(fs.readFileSync(`${dir}/${f}`, 'utf8'));
console.log(JSON.stringify({
  run: o.run, err: o.error, msInit: o.msInitialize, msNew: o.msSessionNew, setModel: o.setModel,
  toolCalls: o.toolCalls.map(t => ({ title: t.title, status: t.status, ms: t.tEnd ? t.tEnd - t.t : null, raw: JSON.stringify(t.rawInput ?? '').slice(0, 220), outBytes: t.outputBytes, out: (t.outputPreview || '').slice(0, 160) })),
  perms: o.permissionRequests, updates: o.updatesByKind,
  prompts: (o.prompts || []).map(p => ({ ms: p.ms, stop: p.result?.stopReason, usage: p.result?.usage, err: p.result?.error })),
  text: o.text.slice(0, 1500),
  models: (o.modelRequests || []).map(m => ({ model: m.model, path: m.path, ua: m.userAgent, sess: !!m.opencodeSession, tools: m.toolCount, toolsTok: m.toolsTokens_o200k, msgTok: m.requestTokens_o200k, reqB: m.requestBytes, in: m.usage?.input_tokens ?? m.usage?.prompt_tokens, cached: m.usage?.input_tokens_details?.cached_tokens ?? m.usage?.prompt_tokens_details?.cached_tokens, out: m.usage?.output_tokens ?? m.usage?.completion_tokens, st: m.status, ms: m.ms })),
  proc: o.processTree, stderr: (o.stderrTail || '').slice(-500),
}, null, 1));
