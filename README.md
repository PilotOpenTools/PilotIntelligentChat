<p align="center"><img src="docs/images/banner.png" alt="PilotIntelligentChat" width="720"></p>

# PilotIntelligentChat

[![CI](https://github.com/PilotOpenTools/PilotIntelligentChat/actions/workflows/ci.yml/badge.svg)](https://github.com/PilotOpenTools/PilotIntelligentChat/actions/workflows/ci.yml)
[![Docs](https://github.com/PilotOpenTools/PilotIntelligentChat/actions/workflows/docs.yml/badge.svg)](https://pilotopentools.github.io/PilotIntelligentChat/)

Чат с ИИ-агентом внутри клиента Pilot-ICE. Агент видит контекст Pilot (текущего пользователя, выбранные объекты, дерево документов, типы и атрибуты) через инструменты, которые модуль отдаёт ему напрямую из клиента. Отдельного входа в Pilot не нужно: агент работает от имени того, кто уже вошёл в клиент.

[![В Pilot-ICE слева открыт документ с рекомендациями по AutoCAD, а справа в чате показана краткая выжимка из него](docs/images/pilot-ice-chat.png)](docs/images/pilot-ice-chat.png)

Окно, агент, провайдеры, история и дополнения общие для разных приложений и живут в отдельном открытом репозитории [NetIntelligentChat](https://github.com/mahach666/NetIntelligentChat), подключённом пакетом NuGet [NetIntelligentChat.Sources](https://www.nuget.org/packages/NetIntelligentChat.Sources). Здесь только то, что относится к Pilot: инструменты, профиль (тексты и подсказки), вкладка клиента, шлюз к SDK. Тот же чат можно встроить в Revit и другие приложения.

Модуль состоит из одной сборки `PilotIntelligentChat.ext2.dll`. Агент по умолчанию встроенный: он работает внутри процесса клиента, не запускает внешних программ и не открывает локальных портов. Это важно там, где политика безопасности запрещает запуск неутверждённых программ.


## Что умеет

- Вкладка «Чат с ИИ» (меню «PilotOpenTools» в главном меню клиента). Ответ приходит потоком.
- Для ACP и внешнего HTTP MCP доступны прямые вызовы Pilot и скрипты с ограниченным ожиданием через `sleep` и `waitFor`.
- Встроенный агент работает через [Code Mode](docs/tools.md). Модель видит две функции, `search` и `execute`. Она запрашивает нужные схемы и может за один вызов найти документы, обработать набор результатов и вернуть короткую сводку.
- [Адаптивное хранение](docs/architecture.md#наборы-инструментов-встроенного-агента) включено по умолчанию. Чат и PilotMCP сжимают таблицы от 1 024 строк в Parquet. Для возврата к прежнему хранению задайте `PILOT_PARQUET=false` перед запуском.
- **Спросить у ИИ:** пункт в контекстном меню объектов (правая кнопка): открывает чат и вписывает в поле ввода начало вопроса про выбранное, вам остаётся дописать вопрос и отправить.
- **История чатов:** список слева, открытие, продолжение беседы, переименование и удаление. Хранится зашифрованной (DPAPI), отключается в настройках.
- **Провайдеры и модели:** несколько провайдеров с OpenAI-совместимым API (OpenAI, Anthropic и Gemini через слой совместимости, DeepSeek, OpenRouter, OpenCode Go и Zen, Groq, Mistral, шлюзы компании, Ollama, LM Studio). Выбор провайдера и модели прямо под полем ввода, список моделей подтягивается у провайдера. Ключи хранятся зашифрованными.
- **Инструменты Pilot:** кто я, поиск объектов, карточка и атрибуты, дочерние объекты, путь от корня, выделение в обозревателе, типы. Они главные: скрытая инструкция велит решать вопросы Pilot ими.
- **Запись:** изменить атрибут, создать объект. По умолчанию запись **выключена**; даже включённая, каждое изменение идёт через карточку «Подтвердить / Отклонить».
- **Файлы компьютера** (по желанию, выключено по умолчанию): чтение, поиск, запись и правка в разрешённых папках. Запись только после карточки.
- **Сеть** (по желанию, выключено по умолчанию): чтение страниц по http и https, в том числе внутренних сервисов, например RAG-сервера; новый узел подтверждается карточкой.
- **Расширения:** внешние серверы MCP (по HTTP; локальные программы stdio только по отдельной галочке), файлы инструкций, свои команды «/имя».
- **Подключаемые модули Pilot:** другие модули клиента отдают чату свои инструменты через `IChatToolSource` (по умолчанию выключены, пользователь включает флажком; запись только по карточке). См. [docs/extensibility.md](docs/extensibility.md).
- Всё это работает **внутри процесса клиента**: без внешних программ и локальных портов. Это важно там, где политика безопасности запрещает запуск неутверждённых программ. Оболочки (shell) у агента нет.
- Необязательно: внешние движки OpenCode и Goose через протокол ACP. Их нужно поставить отдельно, в модуль они не входят.
- Ограничение по базам: можно разрешить чат только в указанных базах Pilot.

## Установка

1. Скачайте `PilotIntelligentChat.zip` со страницы [Releases](https://github.com/PilotOpenTools/PilotIntelligentChat/releases) или соберите сами, см. ниже. Пакет контракта для сторонних модулей `PilotIntelligentChat.Contracts` лежит там же файлом `.nupkg`.
2. Создайте папку `PilotIntelligentChat` в `%LocalAppData%\ASCON\Pilot-ICE Enterprise\Development\` (для режима разработчика) и распакуйте в неё весь архив. Рядом с `PilotIntelligentChat.ext2.dll` должны лежать `Jint.dll`, `Acornima.dll` и папка `bridge`.
3. Перезапустите клиент. В главном меню появится кнопка «PilotOpenTools», в ней пункт «Чат с ИИ».
4. Откройте «Настройки» (кнопка слева внизу): вкладка «Модель», выберите шаблон провайдера, вставьте ключ, нажмите «Получить список» и выберите модель, затем «Проверить подключение». Файлы, сеть и расширения включаются на вкладках «Доступ» и «Расширения».

Удаление: закройте клиент и удалите папку модуля. Настройки и журналы лежат в `%LocalAppData%\PilotIntelligentChat`, их можно удалить отдельно.

## Сборка

Нужны .NET SDK 8 и Windows (на Linux модуль тоже компилируется, но запускать его там негде). Версия пакетов общего чата задана в `Directory.Build.props` (`NicVersion`).

```
git clone https://github.com/PilotOpenTools/PilotIntelligentChat
dotnet build PilotIntelligentChat.sln -c Release
dotnet test tests/PilotIntelligentChat.Core.Tests -c Release
```

Чтобы внешние движки (OpenCode, Goose) не попали в сборку совсем, задайте в csproj плагина `<NicWithExternalEngines>false</NicWithExternalEngines>`.

Debug-сборка на Windows сама копирует модуль в папку `Development` установленного клиента. Подробности в [docs/architecture.md](docs/architecture.md).

## Документация

Те же страницы опубликованы сайтом с поиском: <https://pilotopentools.github.io/PilotIntelligentChat/>. Документация общего чата (библиотека, подключение к своему приложению): <https://mahach666.github.io/NetIntelligentChat/>.

| Файл | О чём |
|---|---|
| [docs/architecture.md](docs/architecture.md) | Устройство модуля, потоки, встроенный и внешние агенты |
| [NetIntelligentChat](https://github.com/mahach666/NetIntelligentChat) | Общий чат: модули, подключение к своему приложению, тесты |
| [docs/extensibility.md](docs/extensibility.md) | Как подключить свои инструменты: модуль Pilot (`IChatToolSource`, пакет с исходниками контракта, образец) или сервер MCP |
| [docs/tools.md](docs/tools.md) | Инструменты Pilot для агента: группы, запись, отчёты, контекст клиента |
| [docs/security.md](docs/security.md) | Куда уходят данные, как защищены ключи и запись, что не защищено |
| [docs/usage.md](docs/usage.md) | Настройки, режимы, типичные сообщения об ошибках |
| [docs/testing.md](docs/testing.md) | Автотесты, проверка на клиенте, идентификаторы UI для автоматизации |
| [CHANGELOG.md](CHANGELOG.md) | Журнал изменений |
| [RELEASING.md](RELEASING.md) | Как выпустить версию: тег, архив модуля, пакет контракта |
| [docs/spike/report.md](docs/spike/report.md) | Отчёт о двух предварительных прогонах (OpenCode, Goose, MCP в клиенте) |

## Лицензия

Apache-2.0, см. [LICENSE](LICENSE). Сторонние компоненты и их условия: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
