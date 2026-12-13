# Выпуск версии

1. Поднимите `Version` в [Directory.Build.props](https://github.com/PilotOpenTools/PilotIntelligentChat/blob/main/Directory.Build.props). Версия общая для всех проектов. Версия общего чата (`NicVersion`) меняется отдельно, когда на nuget.org выходит новая версия пакетов NetIntelligentChat.
2. Перенесите записи из раздела «Не выпущено» в [CHANGELOG.md](CHANGELOG.md) под заголовок новой версии с датой и поправьте ссылки внизу файла. Workflow сверяет только тег с `Version` и наличие раздела версии в `CHANGELOG.md`.
3. Обновите упоминания версии в документации, они не подставляются автоматически: `git grep -n "<предыдущая версия>" -- README.md docs`.
4. Проверьте локально:

   ```powershell
   dotnet build PilotIntelligentChat.sln -c Release -warnaserror
   dotnet test tests/PilotIntelligentChat.Core.Tests -c Release --no-build
   pwsh tools/pack-release.ps1
   ```

   Файлы релиза появятся в `artifacts/`: архив модуля `PilotIntelligentChat.zip` (файлы прямо в корне, без .pdb, как у PilotLookUp: его можно распаковать в папку `Development` клиента), пакет `PilotIntelligentChat.Contracts.<версия>.nupkg` и `SHA256SUMS.txt`.
5. Закоммитьте изменения, поставьте тег и отправьте его:

   ```powershell
   git tag -a v<версия> -m "v<версия>"
   git push origin main v<версия>
   ```

6. Workflow [release.yml](https://github.com/PilotOpenTools/PilotIntelligentChat/blob/main/.github/workflows/release.yml) по тегу `v*` проверит, что версия тега совпадает с `Version`, соберёт и проверит решение, подготовит те же файлы и сразу опубликует релиз на GitHub. Пометку pre-release получают только версии с суффиксом (например `0.2.0-rc.1`). Описание берётся из раздела версии в `CHANGELOG.md`. После тега проверьте страницу релиза и что лаунчер видит новую версию.
7. Там же workflow отправляет пакет `PilotIntelligentChat.Contracts` в nuget.org через Trusted Publishing: на nuget.org должна быть политика для репозитория `PilotOpenTools/PilotIntelligentChat` и файла `release.yml` (владелец пакета mahach, шаблон `PilotIntelligentChat*`), ключ API не хранится. Если публикация из workflow не прошла, отправьте пакет вручную (нужен ключ API):

   ```powershell
   dotnet nuget push artifacts/PilotIntelligentChat.Contracts.<версия>.nupkg --source https://api.nuget.org/v3/index.json --api-key <ключ>
   ```

Публикация пакета в nuget.org необратима: версию можно только скрыть, но не переиспользовать. Перед выпуском на новую версию клиента Pilot проверьте, что модуль в ней загружается: сборка Debug сама копирует его в папку `Development` клиента, список проверенного вживую ведётся в [docs/testing.md](docs/testing.md).
