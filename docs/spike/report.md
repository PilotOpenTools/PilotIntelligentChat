# PilotIntelligentChat: итоги спайков

Это отчёт о двух предварительных прогонах, на которых строился модуль. Рабочий код модуля лежит в `src/`.
Исходники прототипа спайка 2 (`PilotChatMcp.Plugin`, `PilotChatMcp.Bridge`, самопроверка моста) удалены из дерева; они остались в истории git в коммите `cfae42d`.
Конфиги, скрипты и журналы прогонов (каталог `docs/spike/engine/`, в них зашиты пути стенда разработчика) остались только в истории репозитория.

## Спайк 1 (кратко)

OpenCode 2.5.1 и Goose 1.62 сравнивались через ACP поверх отдельного PilotMCP (125 инструментов). Рекомендован **OpenCode в Code Mode**.

Почему OpenCode:
- В Code Mode модель видит один инструмент `execute`. Первый запрос обходится в 1,3–1,5 тыс. токенов против ≈27 тыс.
- Разрешения на пишущие инструменты соблюдаются, сеть из Code Mode закрыта.
- Изоляция от профиля пользователя полная.

Минусы OpenCode:
- Размер 276 МБ, два процесса, ≈400 МБ памяти.
- В Code Mode запрос разрешения показывает код, а не имя инструмента.

Против Goose:
- Пароль хранится в sessions.db в открытом виде.
- В Code Mode обходится `ask_before`.
- Навыки из профиля Windows не отключаются: +5,8 тыс. токенов, и их описания уходят провайдеру.

Главный вывод спайка 1: MCP-сервер должен жить внутри клиента Pilot, на его сессии. Спайк 2 это проверил.

## Спайк 2: MCP внутри клиента

Как устроено: MCP-сервер живёт в модуле клиента Pilot и работает от имени пользователя, который вошёл в клиент. Логин, пароль и отдельная лицензия агенту не нужны: `whoami` вернул пользователя клиента (OTCOCY, Dick).

Стенд: клиент Pilot-ICE Enterprise 26.20.0.65159, демо-база `pilot-ice_ru` (`mahach-lt:5545`), пользователь OTCOCY (администратор), модель deepseek-v4.1-flash через OpenCode Go.

### Что собрано (`inclient/`)

- Модуль `PilotChatMcp.ext2.dll` (net48, WPF, MEF, 102 КБ).
  - Собран против `Ascon.Pilot.SDK.dll` 26.20 из папки клиента (`Private=false`).
  - JSON-RPC свой, на Newtonsoft.Json из клиента: `initialize`, `ping`, `tools/list`, `tools/call`. Пакет ModelContextProtocol не используется.
- Канал между модулем и мостом.
  - Именованный канал `pilotchat-mcp-<guid>`. Доступ к нему только у текущего пользователя Windows (PipeSecurity).
  - Первым сообщением мост передаёт 32-байтовый секрет этого запуска клиента. Одновременно до 4 сессий.
- 8 инструментов.
  - Чтение: `whoami`, `search_objects`, `get_object`, `get_children`, `get_path`, `get_selection`, `get_type`.
  - Запись: `set_attribute`, выполняется только после подтверждения во вкладке модуля.
- Вкладка «PilotChat MCP» открывается пунктом главного меню «PilotChat MCP (спайк)».
  - Показывает журнал вызовов и карточки с кнопками «Подтвердить» и «Отклонить».
  - AutomationId для UI-тестов: `PilotChatMcpOpen`, `PilotChatMcpApprove`, `PilotChatMcpReject`, `PilotChatMcpLog`.
- Мост `pilot-chat-bridge.exe` (net48, 10 КБ).
  - С одной стороны MCP по stdio, с другой канал. Имя канала и секрет берёт из env `PILOT_CHAT_PIPE` и `PILOT_CHAT_SECRET`.
  - Самопроверка на поддельном канале: `inclient/tests/bridge-selfcheck.mjs`.
- Ограничение спайка по базе.
  - Модуль из Development грузится в любой базе. Поэтому канал открывается, только если `IClientInfo.ConnectionString` указывает на `pilot-ice_ru`.
  - Проверено: в 17:39 клиент вошёл в рабочую базу, не из списка разрешённых. Модуль записал `host-disabled` и канал не открыл.
- `inclient/run/connection.json` (имя канала и секрет) нужен только тестовому стенду. Модуль удаляет его при закрытии клиента. В продукте модуль сам запускает агента и передаёт эти значения через env.
- Вне папки спайка создана только папка `%LOCALAPPDATA%\ASCON\Pilot-ICE Enterprise\Development\PilotChatMcp\` с файлами `PilotChatMcp.ext2.dll` и `PilotChatMcp.ext2.pdb`. Чтобы удалить модуль, достаточно удалить папку.

### Замеры

Описания инструментов, токены o200k:

| | Модуль, 8 инструментов | PilotMCP, 125 инструментов |
|---|---|---|
| `tools/list` | 581 (2 982 байт) | 22 055 |
| В среднем на инструмент | 73 | 176 |
| Оценка для 25 / 40 инструментов | ~1 800 / ~2 900 | — |

Самые длинные описания: `set_attribute` 119 токенов, `search_objects` 107, `whoami` 46.

Задержки (`out/inclient/probe-*.json`, `inclient/run/calls.jsonl`, 55 вызовов):
- `initialize` через мост: 136 мс от запуска моста.
- Время в модуле (медиана / максимум):

  | Инструмент | Медиана, мс | Максимум, мс | Примечание |
  |---|---|---|---|
  | `whoami` | 0 | 16 | |
  | `get_object` | 0 | 24 | |
  | `get_type` | 4 | | |
  | `get_path` | 5 | | |
  | `get_selection` | 6 | | |
  | `search_objects` | 20 | | первый поиск 397 мс |
  | `get_children` | 213 | | дети подгружаются с сервера |

- Две сессии одновременно (два моста, параллельно `search_objects` и `whoami`): все 4 вызова успешны, 2–5 мс.
- Запись: `Apply` 4 мс. Сервер подтверждает изменение атрибута через 27–32 мс после `Apply`, создание объекта через 327 мс. Нажатие кнопки через Inspector занимает 0,8–1,4 с.

Агенты через мост (ACP `session/new` с `mcpServers`). Вопросы: «кто я», «найди объекты со словом "проект"», «атрибуты первого»:

| | OpenCode 2.5.1, Code Mode | Goose 1.62, инструменты напрямую |
|---|---|---|
| Инструменты у модели | 1 (`execute`), 257 токенов | 9 (8 + `load_skill`), 757 токенов |
| Вход одного запроса к модели | 1 211–2 672 токена | 7 123–8 199 токенов (из них ~5,8 тыс. — навыки из профиля Windows, см. раздел 2) |
| 3 вопроса | 6,2 / 5,7 / 4,2 с, все `end_turn`, ответы по данным | 6,7 / 4,8 / 5,4 с, все `end_turn`, ответы по данным |
| Запись в тестовый объект | Сначала разрешение ACP «execute», потом карточка во вкладке. Подтверждено, значение изменилось, ответ за 10,6 с | Сначала разрешение ACP «pilot: set attribute», потом карточка во вкладке. Отклонено: модель сообщила об отказе и не повторяла |
| Память | opencode 132 + 337 МБ, мост 26 МБ | goose 98 МБ, мост 26 МБ |

Режим Goose с отложенной загрузкой инструментов (`GOOSE_TOOL_DEFERRAL=lookup`) с модулем не запускался.

### Ответы на вопросы спайка

- **Поток для вызовов SDK.**
  - MEF создаёт модуль не в UI-потоке.
  - Проба из фонового потока: `GetCurrentPerson`, `GetTypes` и построитель поиска работают, `Tabs.GetActiveTabPageTitle` падает с InvalidOperationException (объект чужого потока).
  - `GetRootObject` и `GetCachedObject` в 26.20 бросают NotSupportedException в любом потоке.
  - Вывод: все вызовы SDK, подписки и IObjectModifier — через `Application.Current.Dispatcher`. Так сделано в модуле, работа в UI-потоке занимает до 3 мс на вызов.
- **Как дождаться записи.**
  - `IObjectModifier.Apply()` возвращается сразу, до ответа сервера.
  - Ждём подписку `SubscribeObjects2` на объект до `State=Loaded` и `SynchronizationState=Synchronized`. `SynchronizationAborted` означает отказ сервера.
  - Трасса: `AwaitingForSynchronization` через 1 мс, `Synchronized` через 27 мс.
  - IObjectChangeProcessor для ожидания не подходит: он перехватывает изменения до отправки.
- **Клиент закрыли посреди сессии.**
  - Модуль ловит `Dispatcher.ShutdownStarted`, отменяет ожидающие подтверждения и удаляет файл подключения.
  - Агент получает от моста ошибку JSON-RPC -32001 «Клиент Pilot закрыт или модуль PilotChat MCP выгружен: данные Pilot недоступны. Откройте клиент и начните новый чат.» Так отвечают и висевшая запись, и все следующие `tools/call` и `tools/list`. Мост не падает и завершается, когда агент закрывает stdin.
  - Запись, ждавшая подтверждения, не применилась: значение после перезапуска клиента прежнее.
- **Две сессии одновременно** работают. Лимит 4 задан в модуле.
- **Выделение.**
  - Сервиса выделения в SDK нет. Модуль берёт `SelectedObjects` из `IToolbar<ObjectsViewContext>` и `IMenu<ObjectsViewContext>`.
  - Inspector выделил объект в проводнике, и `get_selection` вернул его вместе с заголовком активной вкладки.

### Ограничения SDK и что нашлось

- `IObjectsRepository.GetType(имя)` для неизвестного имени возвращает пустой тип (`Name=""`), а не null. В модуле исправлено (`FindType`): после исправления вызов возвращает «Тип не найден: folder».
- `Search` и `SubscribeObjects` устарели, нужны `Search2` и `SubscribeObjects2`. `GetRootObject` и `GetCachedObject` не поддерживаются.
- Ошибка самого клиента 26.20.
  - Демо-документ «Просто, как раз-два-три» открыт в просмотрщике, и панель замечаний падает с «Unknown MarkupSubtype: FreeText» (`Ascon.Pilot.XpsRender.Annotations`). Появляется модальное окно ошибки.
  - Клиент запоминает позицию проводника, поэтому окно появлялось и при следующем запуске.
  - Ушло после перехода проводника на папку «Проекты 2024», третий запуск прошёл без ошибки.
- Если клиент закрывают, пока запись ждёт подтверждения, модуль пишет в журнал TaskCanceledException вместо «Cancelled». Ответ модуля агенту всё равно не доходит, агент видит только ошибку моста -32001.
- В тестовом клиенте ACP (`acp-client.mjs`) правило записи не распознало заголовок Goose «pilot: set attribute». На прогон это не повлияло: там было разрешено всё.

### PilotTestingTools на клиенте 26.20

- Inspector 0.5.0 взят из релиза GitHub, SHA256 совпал. Лежит в `testing/inspector/`.
- С клиентом 26.20 работают `dump` (дерево и скриншот) и `click` по AutomationId и по имени. Через Inspector я:
  - открыл вкладку модуля пунктом главного меню;
  - 5 раз нажал «Подтвердить» или «Отклонить» (`scripts/ui-confirm.sh`);
  - выделил объект в проводнике;
  - закрыл окно ошибки клиента.
- Не сработало: `row` не находит объекты в проводнике в режиме плиток (элементы ListBoxItem) — «Строка не найдена: Проекты 2024». Обошёл через `click` по имени. Сам инструмент не чинил.
- Inspector по умолчанию ищет процесс Pilot-BIM, для ICE имя процесса передаётся явно.
- PilotTestHost (в Development стоит 0.3.0) и тесты `[PilotFact]` не понадобились. Модуль и так работает в процессе клиента, а потоки и запись проверены через канал (`spike/thread_probe`). Команду `pilottest --login` я не запускал, сохранённый вход клиента не менял.
- Ручных действий осталось одно: переключить вход клиента на демо-базу (это сделал пользователь). Запуск и закрытие клиента и все клики шли автоматически.

### Время

17:15–18:00: около 25 минут работы и около 20 минут ожидания входа клиента в демо-базу.

### Что решить

1. Подтверждение записи сейчас двойное: разрешение ACP в чате и карточка во вкладке Pilot. В продукте достаточно одного. Карточка в клиенте видна пользователю Pilot и не зависит от агента.
2. Транспорт: именованный канал с секретом сделан и проверен. Если нужен HTTP на localhost, его придётся защищать так же.
3. Набор инструментов: 25–40 инструментов займут около 1,8–2,9 тыс. токенов. В Code Mode OpenCode модель видит один `execute` (257 токенов) при любом их числе.
4. Тестовый объект «PilotChat spike test (агент OpenCode)» (`49bb2f8b-4334-4a2f-869e-94d14b2ebf85`) по решению пользователя удалён в 18:01 в корзину pilot-ice_ru.
   - Способ: метод стенда `spike/delete_test_object`, вызов `IObjectModifier.DeleteById` с подтверждением во вкладке модуля.
   - Метод отказывает, если объект не называется «PilotChat spike test…», имеет дочерние объекты или создан не текущим пользователем.
   - Сервер подтвердил удаление через 188 мс. Поиск объект больше не находит, в корне базы снова 6 исходных объектов.
   - Окончательно не удалён (`DeletePermanently` не вызывался): объект лежит в корзине и его можно восстановить.

## Решения пользователя (10.12.2026)

1. Агент и MCP подключаются как угодно. Пользователь волен подключить что угодно, как это сделано в OpenCode и Goose; транспорт модуля не должен этому мешать.
2. Репозиторий приватный, создан этот.
3. Для двойного подтверждения записи (разрешение в чате и карточка во вкладке Pilot) нужен переключатель.

## Перенос в боевой код

### Вызовы SDK (Ascon.Pilot.SDK 26.20)

Модуль экспортирует через MEF:
- `IMenu<MainViewContext>` — пункт главного меню; индекс пункта `builder.Count`.
- `IToolbar<ObjectsViewContext>` и `IMenu<ObjectsViewContext>` — из них берётся `context.SelectedObjects`. Сервиса выделения в SDK нет.

В `[ImportingConstructor]` модуль получает:
- `IObjectsRepository`
- `ITabServiceProvider`
- `ISearchService` (`AllowDefault`)
- `IObjectModifier` (`AllowDefault`)
- `IClientInfo` (`AllowDefault`)

Чтение:

| Задача | Вызовы |
|---|---|
| Текущий пользователь | `GetCurrentPerson()`, `GetOrganisationUnit()` для должностей, `GetDatabaseId()` |
| Загрузка объектов | `SubscribeObjects2(ids)`; ждать, пока каждый объект станет `DataState.Loaded` или `NonExistent` |
| Поиск | `ISearchService.GetObjectQueryBuilder()` и `.Must(...)`: `ObjectFields.AllText.Be(...)`, `ObjectFields.ObjectState.BeAnyOf(Alive)`, `ObjectFields.TypeId.Be(...)`, `.MaxResults(n)`, затем `Search2(builder)`. Ждать результат `SearchResultKind.Remote`, при таймауте брать последний `Local` |
| Типы | `GetType(name)`, `GetType(id)`, `GetTypes()` |
| Вкладка | `ITabServiceProvider.OpenTabPage(title, FrameworkElement, true)`; `GetActiveTabPageTitle()` |
| База и сервер | `IClientInfo.ConnectionString`: адрес сервера и базы без учётных данных |

Запись:

| Задача | Вызовы |
|---|---|
| Изменить атрибут | `IObjectModifier.Clear()` → `EditById(id).SetAttribute(name, value)` → `Apply()` → `Clear()` в `finally` |
| Создать объект | `CreateById(id, parentId, type).SetAttribute(...)` |
| Удалить в корзину | `DeleteById(id)`; окончательно — `DeletePermanently(id)` |

`SetAttribute` вызывается с типом значения по `AttributeType`: String → string, Integer → long, Double → double, Decimal → decimal, DateTime → DateTime. Остальные типы в прототипе не поддержаны.

Не использовать:
- `GetRootObject()` и `GetCachedObject()` бросают NotSupportedException в 26.20.
- `Search()` и `SubscribeObjects()` устарели.
- `GetType(имя)` для неизвестного имени возвращает пустой тип (`Name == ""`), а не null. Проверять имя (`McpTools.FindType`).

### UI-поток

- MEF создаёт модуль не в UI-потоке (`threadIsUi=false` в журнале).
- Все вызовы SDK, подписки, `IObjectModifier` и WPF идут через `Application.Current.Dispatcher` (`McpTools.Ui<T>`, `Dispatcher.InvokeAsync`). Из фонового потока часть вызовов падает: например, `GetActiveTabPageTitle` с InvalidOperationException.
- `ObservableWait.RunAsync` подписывается и отписывается в UI-потоке, условие проверяет в `OnNext` и ограничен таймаутом.
- Чтение и разбор JSON-RPC идут в фоне. Каждый запрос обрабатывается своей задачей, ответы отправляются в канал под блокировкой.

### Как ждать результат записи

1. `Apply()` возвращается сразу, за 4 мс, до ответа сервера.
2. Подписка `SubscribeObjects2([id])` ждёт `State == Loaded` и `SynchronizationState != AwaitingForSynchronization`.
3. `Synchronized` означает, что сервер принял изменение. `SynchronizationAborted` — что отклонил; изменение тогда остаётся в очереди отправки клиента, и через SDK его не отменить.
4. Для атрибута дополнительно сверяется новое значение.

Измерено: сервер подтверждает изменение атрибута через 27–32 мс, создание объекта через 327 мс, удаление в корзину через 188 мс. `IObjectChangeProcessor` для ожидания не нужен: он перехватывает изменения до отправки.

### Подтверждение и UI-тесты

- Запрос на запись кладёт карточку в `Confirmations.Pending` (UI-поток) и ждёт решения с таймаутом 2 минуты.
- Если вкладка закрыта, она открывается. При закрытии клиента все ожидания отменяются.
- AutomationId для PilotUITesting Inspector:

  | AutomationId | Элемент |
  |---|---|
  | `PilotChatMcpOpen` | пункт главного меню; задаётся именем пункта в `IMenuBuilder` |
  | `PilotChatMcpApprove` | кнопка «Подтвердить» |
  | `PilotChatMcpReject` | кнопка «Отклонить» |
  | `PilotChatMcpLog` | список журнала |

- Пример: `PilotUITesting.Inspector.exe click Ascon.Pilot.PilotEnterprise "id=PilotChatMcpApprove" <outDir> 1000`.

### Что в прототипе только для спайка

Перед релизом убрать или заменить:
- `Host.RunDir` — зашитый путь папки спайка. Там лежат `connection.json` с именем канала и секретом и `calls.jsonl`. В продукте модуль сам запускает агента и передаёт `PILOT_CHAT_PIPE` и `PILOT_CHAT_SECRET` через env.
- `Host.AllowedDatabase = "pilot-ice_ru"`: канал открывается только в демо-базе.
- Методы канала `spike/thread_probe`, `spike/create_test_object`, `spike/delete_test_object` и файл `ThreadProbe.cs`.
- Сборка ссылается на SDK из `C:\Program Files\ASCON\Pilot-ICE Enterprise` (`PilotDir` в csproj, `Private=false`). Для CI нужен пакет NuGet Ascon.Pilot.SDK, на nuget.org есть версии до 26.23.

Манифеста у модуля нет: для загрузки из `%LOCALAPPDATA%\ASCON\Pilot-ICE Enterprise\Development\<Имя>\` клиенту достаточно файла `*.ext2.dll`. Модуль и мост собираются под net48. Мост использует Newtonsoft.Json 13 и кладёт его рядом с собой.
