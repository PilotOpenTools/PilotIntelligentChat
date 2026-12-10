// Writes the isolated OpenCode config (oc-home/config/opencode/opencode.jsonc).
// Usage: node gen-opencode-config.mjs <codemode:on|off> [provider/model] [proxyBaseURL] [extraAsk comma list] [pilotmcp|inclient]
import fs from 'node:fs';
const ROOT = 'C:/Users/user/pilot-spike';
const [codemode = 'on', model, proxy, extraAsk = '', target = 'pilotmcp'] = process.argv.slice(2);
const write = JSON.parse(fs.readFileSync(`${ROOT}/scripts/write-tools.json`, 'utf8'));

const systemInclient = [
  'Ты ассистент внутри клиента Pilot-ICE (СЭД/PDM). Отвечай по-русски, кратко и по делу.',
  'Данные бери только через инструменты сервера pilot: они работают от имени пользователя, вошедшего в клиент.',
  'Не выдумывай объекты, GUID и значения атрибутов. Найти объект: search_objects; прочитать: get_object.',
  'Изменение атрибута (set_attribute) пользователь подтверждает кнопкой во вкладке модуля; если он отказал, не повторяй попытку.',
].join('\n');

const system = [
  'Ты ассистент внутри клиента Pilot-ICE (СЭД/PDM). Отвечай по-русски, кратко и по делу.',
  'Данные бери только через инструменты сервера pilot. Не выдумывай объекты, GUID и тексты документов.',
  'Если в запросе есть GUID объекта, начинай с GetObject. Для поиска документов используй Search/SearchByText,',
  'для текста документа GetDocumentText. Bulk-инструменты возвращают путь к JSONL-файлу: читай его через ReadFile/FilterObjects.',
  'Любое изменение данных требует подтверждения пользователя.',
].join('\n');

const permissions = [
  { action: '*', resource: '*', effect: 'deny' },
  { action: 'pilot_*', resource: '*', effect: 'allow' },
  ...[...write, ...extraAsk.split(',').filter(Boolean)].map(t => ({ action: `pilot_${t}`, resource: '*', effect: 'ask' })),
  { action: 'execute', resource: '*', effect: codemode === 'on' ? 'allow' : 'deny' },
];

const cfg = {
  $schema: 'https://opencode.ai/config.json',
  update: 'disable',
  snapshots: false,
  default_agent: 'pilot',
  agents: {
    pilot: { mode: 'primary', description: 'Pilot assistant', system: target === 'inclient' ? systemInclient : system, permissions },
    build: { disabled: true }, plan: { disabled: true }, general: { disabled: true }, explore: { disabled: true },
    // keep maintenance agents (session title, summary, compaction) on the chosen model instead of the provider's default small model
    ...(model ? { title: { disabled: true }, summary: { model }, compaction: { model } } : {}),
  },
  permissions: [{ action: '*', resource: '*', effect: 'deny' }],
  mcp: { servers: { pilot: { type: 'local', command: [target === 'inclient' ? `${ROOT}/inclient/PilotChatMcp.Bridge/bin/Release/net48/pilot-chat-bridge.exe` : `${ROOT}/pilotmcp/PilotMCP.exe`], disabled: true, codemode: codemode === 'on', protocol: 'legacy' } } },
};
if (model) cfg.model = model;
if (proxy && model) {
  const provider = model.split('/')[0];
  cfg.providers = { [provider]: { settings: { baseURL: proxy } } };
}
fs.mkdirSync(`${ROOT}/oc-home/config/opencode`, { recursive: true });
fs.writeFileSync(`${ROOT}/oc-home/config/opencode/opencode.jsonc`, JSON.stringify(cfg, null, 2));
console.log(`written: codemode=${codemode} model=${model || '-'} proxy=${proxy || '-'} target=${target}`);
