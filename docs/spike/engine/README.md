# Движки агента: конфиги, запуск, журналы ACP

Здесь лежит то, на чём работали прогоны спайков 1 и 2 на ПК разработчика (Windows 11, Pilot-ICE 26.20, демо-база `pilot-ice_ru`).

В скриптах зашит корень стенда `C:/Users/user/pilot-spike`, ниже он записан как `ROOT`.

Ключей и паролей в файлах нет. Ключ провайдера и секрет канала модуля передавались только через переменные окружения процессов и ниже обозначены как `<ключ из env>` и `<секрет канала из env>`.

## Состав

| Путь | Что это |
|---|---|
| `opencode/opencode.jsonc` | Изолированный конфиг OpenCode из прогонов спайка 2 (in-client) |
| `opencode/gen-opencode-config.mjs` | Генератор этого конфига: Code Mode, модель, прокси, список «ask», цель `pilotmcp` или `inclient` |
| `goose/config.yaml` | Конфиг Goose: режим `approve`, телеметрия выключена, все встроенные расширения выключены |
| `goose/permission.yaml` | Права инструментов Goose: `always_allow` и `ask_before` |
| `goose/prompts/system.md` | Системный промпт Goose из спайка 1, для in-client не менялся |
| `acp/acp-client.mjs` | Тестовый ACP-клиент: JSON-RPC по stdio, автоответ на `session/request_permission`, журнал обмена |
| `acp/secret.mjs` | Чтение секретов из env и их вычистка (`redact`) из всего, что пишется на диск |
| `acp/write-tools.json` | Пишущие инструменты PilotMCP спайка 1; для in-client к ним добавляется `set_attribute` |
| `acp/llm-proxy.mjs` | Прокси между агентом и провайдером: считает токены и байты, заголовки авторизации не пишет |
| `acp/mcp-call.mjs` | Прямой вызов модуля через мост, без агента: `node mcp-call.mjs <tool или метод/с/слешем> '<json>' …` |
| `acp/probe-inclient.mjs` | Замеры модуля: токены `tools/list`, задержки, две сессии параллельно, проверка потоков |
| `acp/close-test.mjs` | Закрытие клиента Pilot посреди сессии: что видит агент |
| `acp/ui-confirm.sh` | Нажатие «Подтвердить» или «Отклонить» во вкладке модуля через PilotUITesting Inspector |
| `scen/*.json` | Сценарии прогонов спайка 2: чтение и запись для OpenCode и Goose |
| `logs/opencode-write.acp.jsonl` | Полный обмен ACP с OpenCode: запись атрибута, запрос разрешения, подтверждение во вкладке |
| `logs/goose-write.acp.jsonl` | Полный обмен ACP с Goose: запись атрибута, запрос разрешения, отказ во вкладке |
| `samples/whoami.json`, `samples/search_objects-проект.json` | Ответы инструментов модуля на демо-базе |

## Версии и источники

Все архивы скачаны с GitHub Releases. Их SHA256 совпал с `digest`, который GitHub публикует для этих файлов (проверено через `gh api …/releases/tags/<tag>`).

| Движок | Архив | SHA256 архива |
|---|---|---|
| OpenCode 2.5.1 | https://github.com/anomalyco/opencode/releases/download/v2.5.1/opencode-windows-x64.zip | `0072544b2a8bc9c8abbd866c7989bf41e70e8ff003b077acec8edbe63e7fe430` |
| Goose 1.62.0 | https://github.com/aaif-goose/goose/releases/download/v1.62.0/goose-x86_64-pc-windows-msvc.zip | `918cc14ba4c9c07683ee99492c2e0e0ea3d229c76fba359e8c4318bf64141207` |
| goose-acp 1.62.0 | https://github.com/aaif-goose/goose/releases/download/v1.62.0/goose-acp-x86_64-pc-windows-msvc.zip | `4e001b1d8ce554b6ca0f72fa2367db7631dfe5965ccafa59901c2761a767e0ba` |

Распакованные файлы:

| Файл | Размер | SHA256 | `--version` |
|---|---|---|---|
| `ROOT/opencode/opencode.exe` | 276 450 696 | `d0861603553b7c5d247c7ade3b012cfada9214fd3d12b48dc43c64299e33b049` | `opencode v2.5.1` |
| `ROOT/goose/goose-package/goose.exe` | 176 493 056 | `3082fbc3eba628d7bff8ec220ab5b75b97a03a94bde5bacd643ec6a0c26f9c6a` | `1.62.0` |
| `ROOT/goose-acp/goose-acp.exe` | 20 712 448 | `453eacd3b61f49ab3734d4e0c69a92912ab75a26984a077536be52d53415ebfc` | `goose-acp 1.62.0` |

В прогонах in-client Goose запускался как `goose.exe acp`; отдельный `goose-acp.exe` использовался только в спайке 1.

Модель: `deepseek-v4.1-flash` из подписки OpenCode Go.

## Прокси провайдера

Оба агента ходили к провайдеру через `acp/llm-proxy.mjs`, по отдельному порту на агента:

```
node scripts/llm-proxy.mjs 18801 https://opencode.ai/inference/go/openai oc-go
node scripts/llm-proxy.mjs 18802 https://opencode.ai/inference/go/openai goose-go
```

Прокси приклеивает путь запроса к адресу upstream и пересылает заголовок авторизации агента как есть. На диск он пишет тела запросов и ответов (в `ROOT/out/llm/<label>/`, в репозиторий не входят), но не заголовки.

Без прокси агентам указывается сам адрес провайдера вместо `http://127.0.0.1:1880x/v1`.

## OpenCode в режиме ACP

Конфиг генерировался так:

```
node scripts/gen-opencode-config.mjs on opencode-go/deepseek-v4.1-flash http://127.0.0.1:18801/v1 set_attribute inclient
```

Что в нём важно:
- `default_agent: "pilot"`. Свой агент `pilot` (`mode: primary`) с системным промптом под модуль. Агенты `build`, `plan`, `general`, `explore`, `title` отключены. `summary` и `compaction` посажены на ту же модель.
- Права: глобально `deny` на всё. У агента `pilot`: `pilot_*` разрешены, пишущие (`pilot_set_attribute` и инструменты PilotMCP из `write-tools.json`) — `ask`, `execute` (Code Mode) — `allow`.
- `mcp.servers.pilot`: `codemode: true`, `protocol: "legacy"`, `disabled: true`. Сам сервер приходит от клиента в `session/new.mcpServers` (см. ниже). Запись в конфиге стояла во всех прогонах; работает ли Code Mode для сервера из ACP без неё, отдельно не проверялось.
- `update: "disable"`, `snapshots: false`, `providers.opencode-go.settings.baseURL` — адрес прокси.

Запуск (так его делает `acp-client.mjs`):

| | |
|---|---|
| Исполняемый файл | `ROOT/opencode/opencode.exe` |
| Аргументы | `acp` |
| Рабочая папка | `ROOT/work` (пустая) |
| `XDG_CONFIG_HOME` | `ROOT/oc-home/config` (конфиг лежит в `opencode/opencode.jsonc` внутри) |
| `XDG_DATA_HOME`, `XDG_CACHE_HOME`, `XDG_STATE_HOME` | `ROOT/oc-home/data`, `…/cache`, `…/state` |
| `USERPROFILE`, `HOME` | `ROOT/oc-home/home`: чтобы OpenCode не подхватывал `~/.agents`, `~/.claude` и прочее из профиля |
| `OPENCODE_DISABLE_AUTOUPDATE`, `OPENCODE_DISABLE_CLAUDE_CODE`, `OPENCODE_DISABLE_CLAUDE_CODE_PROMPT`, `OPENCODE_DISABLE_PROJECT_CONFIG` | `1` |
| `OPENCODE_API_KEY` | `<ключ из env>` |
| `TEMP`, `TMP` | `ROOT/tmp` |

Переменные `PILOT_*` из окружения агента удаляются.

## Goose в режиме ACP

| | |
|---|---|
| Исполняемый файл | `ROOT/goose/goose-package/goose.exe` |
| Аргументы | `acp` |
| Рабочая папка | `ROOT/work` |
| `GOOSE_PATH_ROOT` | `ROOT/goose-home` (конфиги из `goose/` лежат в `goose-home/config/`) |
| `GOOSE_DISABLE_KEYRING` | `1` |
| `GOOSE_PROVIDER` | `openai` |
| `GOOSE_MODEL` | `deepseek-v4.1-flash` |
| `OPENAI_BASE_URL` | `http://127.0.0.1:18802/v1` |
| `OPENAI_API_KEY` | `<ключ из env>` |
| `OPENAI_CUSTOM_HEADERS` | `x-opencode-session=<имя прогона>` |
| `USERPROFILE`, `HOME` | `ROOT/goose-home/home` |
| `GOOSE_TOOL_DEFERRAL` | `lookup` — только в `ic-goose-deferral-read`, этот сценарий не запускался |
| `TEMP`, `TMP` | `ROOT/tmp` |

Эти переменные заданы в `agentEnv` сценариев Goose. В `config.yaml` выключены все встроенные расширения: `analyze`, `todo`, `apps`, `chatrecall`, `extensionmanager`, `scheduler`, `summon`, `summarize`, `code_execution`, `developer`, `tom`. Навыки из профиля Windows этим не отключаются (см. спайк 1 в `../REPORT.md`).

## MCP-сервер в session/new

Клиент передаёт агенту только мост к модулю. Логина и пароля Pilot у агента нет:

```json
{
  "cwd": "C:\\Users\\user\\pilot-spike\\work",
  "mcpServers": [{
    "name": "pilot",
    "command": "ROOT/inclient/PilotChatMcp.Bridge/bin/Release/net48/pilot-chat-bridge.exe",
    "args": [],
    "env": [
      { "name": "PILOT_CHAT_PIPE", "value": "pilotchat-mcp-<из connection.json>" },
      { "name": "PILOT_CHAT_SECRET", "value": "<секрет канала из env>" }
    ]
  }]
}
```

Имя канала и секрет модуль пишет при старте в `ROOT/inclient/run/connection.json`; `acp-client.mjs` читает их оттуда и добавляет секрет в `redact`. В продукте их должен передавать сам модуль, когда запускает агента.

## Прогон сценария

```
node scripts/acp-client.mjs scen/ic-oc-write.json
```

Ключ провайдера подавался в env процесса `acp-client.mjs`; на ПК это делал отдельный скрипт-обёртка, в репозиторий он не входит. Агент наследует env клиента.

Поле `permission` сценария задаёт, как клиент отвечает на `session/request_permission`: `allow-all`, `reject-all` или `allow-read-reject-write` (пишущий инструмент определяется по `write-tools.json` и `set_attribute`).

Пишущий вызов проходит два подтверждения:
1. ACP: `session/request_permission`, на него отвечает клиент.
2. Карточка во вкладке модуля в клиенте Pilot. В прогонах её нажимал `ui-confirm.sh approve|reject` через PilotUITesting Inspector 0.5.0.

## Журналы ACP

Одна строка — одно сообщение: `{"t": мс от старта, "dir": "out" | "in" | "exit", "msg": JSON-RPC}`.

В обоих журналах есть `initialize`, `session/new`, `session/prompt`, вызовы инструментов, `session/request_permission` и ответ клиента. Тексты документов в них не попали: агенты читали только тестовый объект и его тип.

`logs/opencode-write.acp.jsonl` (OpenCode, Code Mode):
- Модель видит один инструмент `execute` и пишет код вида `await tools.pilot.set_attribute({...})`.
- Запрос разрешения приходит с `title: "execute"` и полным кодом в `rawInput`, без имени вложенного инструмента.
- Клиент ответил `allow_once`, карточку во вкладке подтвердили, атрибут изменён.

`logs/goose-write.acp.jsonl` (Goose, инструменты напрямую):
- Запрос разрешения приходит с `title: "pilot: set attribute"` и аргументами инструмента в `rawInput`.
- Клиент ответил `allow_once`, карточку во вкладке отклонили. Инструмент вернул ошибку «Пользователь отклонил изменение…», и Goose сообщил об отказе.

Объект `49bb2f8b-4334-4a2f-869e-94d14b2ebf85` из журналов — тестовый объект спайка. После прогонов он удалён в корзину демо-базы.

## Ответы инструментов

`samples/` — ответы модуля на демо-базе `pilot-ice_ru` под учёткой OTCOCY, сняты из журнала прогона `ic-oc-read`. Это демо-данные, не секрет.
