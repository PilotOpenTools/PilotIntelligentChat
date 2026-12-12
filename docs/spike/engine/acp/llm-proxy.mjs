// Logging reverse proxy between an agent and its model provider: records exactly which tools and
// how many bytes the agent sends per model request, plus the usage the provider reports.
// Request/response bodies go to out/llm/ (local only); auth headers are never logged.
// Usage: node llm-proxy.mjs <port> <upstreamBase e.g. https://openrouter.ai/api/v1> <label>
import http from 'node:http';
import fs from 'node:fs';
import { redact } from './secret.mjs';
import { createRequire } from 'node:module';
const { encode } = createRequire(import.meta.url)('../tools/node_modules/gpt-tokenizer/cjs/encoding/o200k_base.js');

const [port, upstream, label = 'llm'] = process.argv.slice(2);
const dir = `C:/Users/user/pilot-spike/out/llm/${label}`;
fs.mkdirSync(dir, { recursive: true });
let n = 0;

function usageFrom(text) {
  // Last usage seen in a JSON body or SSE stream (Chat Completions: .usage; Responses: .response.usage).
  let u = null;
  const tryObj = o => { const x = o?.usage || o?.response?.usage; if (x) u = x; };
  try { tryObj(JSON.parse(text)); } catch { /* SSE */ }
  for (const line of text.split(/\r?\n/)) {
    if (!line.startsWith('data:')) continue;
    try { tryObj(JSON.parse(line.slice(5))); } catch { /* [DONE] or partial */ }
  }
  return u;
}

http.createServer((req, res) => {
  const chunks = [];
  req.on('data', c => chunks.push(c));
  req.on('end', async () => {
    const id = String(++n).padStart(3, '0');
    const body = Buffer.concat(chunks);
    const t0 = Date.now();
    let summary = {
      id, method: req.method, path: req.url, requestBytes: body.length,
      userAgent: req.headers['user-agent'], opencodeSession: req.headers['x-opencode-session'] || null,
      headerNames: Object.keys(req.headers).filter(h => !/authorization|api-key|cookie/i.test(h)),
    };
    try {
      const j = JSON.parse(body.toString('utf8'));
      const tools = j.tools || [];
      summary.model = j.model;
      summary.toolCount = tools.length;
      summary.toolNames = tools.map(t => t.name || t.function?.name);
      summary.toolsBytes = Buffer.byteLength(JSON.stringify(tools));
      summary.toolsTokens_o200k = encode(JSON.stringify(tools)).length;
      summary.messages = (j.messages || j.input || []).length;
      const sys = j.system ?? j.instructions ?? (j.messages || j.input || []).filter(m => m.role === 'system' || m.role === 'developer').map(m => m.content);
      summary.systemBytes = Buffer.byteLength(JSON.stringify(sys ?? ''));
      summary.requestTokens_o200k = encode(JSON.stringify(j.messages || j.input || [])).length;
      fs.writeFileSync(`${dir}/${id}-request.json`, redact(JSON.stringify(j, null, 1)));
    } catch { summary.nonJson = true; }

    const headers = { ...req.headers };
    delete headers.host; delete headers['content-length']; delete headers['accept-encoding'];
    const url = upstream.replace(/\/$/, '') + req.url;
    let up;
    try {
      up = await fetch(url, { method: req.method, headers, body: ['GET', 'HEAD'].includes(req.method) ? undefined : body });
    } catch (e) {
      summary.error = e.message;
      fs.appendFileSync(`${dir}/index.jsonl`, JSON.stringify(summary) + '\n');
      res.writeHead(502); res.end(String(e.message)); return;
    }
    const outHeaders = {};
    up.headers.forEach((v, k) => { if (!['content-encoding', 'content-length', 'transfer-encoding'].includes(k)) outHeaders[k] = v; });
    res.writeHead(up.status, outHeaders);
    let text = '';
    const dec = new TextDecoder();
    for await (const c of up.body) { res.write(c); text += dec.decode(c, { stream: true }); }
    res.end();
    summary.status = up.status;
    summary.ms = Date.now() - t0;
    summary.responseBytes = Buffer.byteLength(text);
    summary.usage = usageFrom(text);
    fs.writeFileSync(`${dir}/${id}-response.txt`, redact(text));
    fs.appendFileSync(`${dir}/index.jsonl`, JSON.stringify(summary) + '\n');
  });
}).listen(Number(port), '127.0.0.1', () => console.log(`proxy ${label} :${port} -> ${upstream}`));
