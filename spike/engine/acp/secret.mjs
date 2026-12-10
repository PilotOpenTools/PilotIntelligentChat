import fs from 'node:fs';
// Secrets reach these scripts only through process env (scripts/run.ps1 copies them from the
// user's User-scope env vars). redact() must wrap anything written to disk or stdout.
const NAMES = ['PILOT_SPIKE_PASSWORD', 'OPENCODE_API_KEY', 'OPENROUTER_API_KEY', 'ANTHROPIC_API_KEY', 'OPENAI_API_KEY'];
const secrets = NAMES.map(n => process.env[n]).filter(s => s && s.length >= 3);

// Secrets discovered at run time (e.g. the in-client module's pipe secret) are redacted too.
export function addSecret(s) {
  if (s && s.length >= 3 && !secrets.includes(s)) secrets.push(s);
}
export function inclientConnection() {
  const c = JSON.parse(fs.readFileSync('C:/Users/user/pilot-spike/inclient/run/connection.json', 'utf8'));
  addSecret(c.secret);
  return c;
}
export const BRIDGE = 'C:/Users/user/pilot-spike/inclient/PilotChatMcp.Bridge/bin/Release/net48/pilot-chat-bridge.exe';

export function pilotCreds() {
  const login = process.env.PILOT_SPIKE_LOGIN, password = process.env.PILOT_SPIKE_PASSWORD;
  return login && password ? { login, password } : null;
}
export function redact(text) {
  let t = String(text);
  for (const s of secrets) t = t.split(s).join('***');
  return t;
}
export function containsSecret(text) {
  const t = String(text);
  return secrets.some(s => t.includes(s));
}
