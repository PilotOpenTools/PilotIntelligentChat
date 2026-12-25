# Сторонние компоненты

Исходный код PilotIntelligentChat распространяется по лицензии [Apache 2.0](LICENSE). Архив модуля (`PilotIntelligentChat-module-<версия>.zip`) содержит сторонние библиотеки на их собственных условиях. Список составлен по сборкам, которые попадают в архив; лицензия и правообладатель взяты из `.nuspec` пакетов NuGet.

## В файле модуля `PilotIntelligentChat.ext2.dll`

- Для хранения таблиц вшиты `NetIntelligentChat.Parquet` (Apache-2.0, mahach666), Parquet.Net 5.3.0 (MIT, Ivan Gavryliuk), IronCompress 1.6.3 (Apache-2.0, Ivan Gavryliuk), Snappier 1.3.3 (BSD-3-Clause, © 2011–2020 Google, Inc. and Snappier Authors) и ZstdSharp.Port 0.8.1 (MIT, © 2024 Oleg Stepanischev).
- Дополнительные зависимости Microsoft (MIT, © Microsoft Corporation) включают Microsoft.IO.RecyclableMemoryStream 3.0.1, Microsoft.Bcl.AsyncInterfaces 9.0.21, System.IO.Pipelines, System.Text.Json и System.Text.Encodings.Web 9.0.10, System.Threading.Tasks.Extensions 4.6.3 и System.ValueTuple 4.5.0.

- Для Code Mode в модуль вшиты [Jint](https://github.com/sebastienros/jint) 4.18.2 (BSD-2-Clause, © Sebastien Ros) и [Acornima](https://github.com/adams85/acornima) 1.9.1 (BSD-3-Clause, © Adam Simon).
- [NetIntelligentChat](https://github.com/mahach666/NetIntelligentChat) (пакеты `NetIntelligentChat.Core` и `NetIntelligentChat.Sources`): Apache-2.0, автор mahach666. Исходники пакета компилируются в сборку модуля.
- [PdfPig](https://github.com/UglyToad/PdfPig) 0.1.16 (`UglyToad.PdfPig`, `.Core`, `.Fonts`, `.Tokenization`, `.Tokens`, `.DocumentLayoutAnalysis`, `.Package`): Apache-2.0. Сборки вшиты в модуль ресурсами и используются для чтения текста PDF только тогда, когда клиент не нашёл подходящую версию сам.
- Библиотеки совместимости Microsoft, которые нужны PdfPig на .NET Framework: `Microsoft.Bcl.HashCode` 6.0.0, `System.Buffers` 4.6.0, `System.Memory` 4.6.0, `System.Numerics.Vectors` 4.6.0, `System.Runtime.CompilerServices.Unsafe` 6.1.2. Лицензия MIT, © Microsoft Corporation, [licenses/MIT.txt](licenses/MIT.txt). Вшиты так же, как PdfPig.
- Образцы отчётов `.repx` (15 файлов в `src/PilotIntelligentChat.Core/Reports/Samples`) взяты из проекта [PilotMCP](https://github.com/PilotOpenTools/PilotMCP): Apache-2.0.

Перечисленные библиотеки, включая `Jint` и `Acornima` рядом с модулем, изменены при сборке: имя сборки получает префикс `PilotIntelligentChat.`, ссылки между ними обновлены, подпись строгого имени снята ([IsolateLibraries.targets](https://github.com/PilotOpenTools/PilotIntelligentChat/blob/main/src/Build/IsolateLibraries.targets), перенесён из [RevitIntelligentChat](https://github.com/mahach666/RevitIntelligentChat), Apache-2.0). Код библиотек не менялся.

## В папке `bridge` архива модуля

- `nic-bridge.exe` (мост для внешних движков, часть NetIntelligentChat): Apache-2.0.
- `Newtonsoft.Json.dll` 13.0.3: MIT, © James Newton-King, [licenses/MIT.txt](licenses/MIT.txt).

## Используются при сборке, в архив не входят

- `Ascon.Pilot.SDK` и `Ascon.Pilot.Server.Api` 26.20.0 (ASCON): Apache-2.0 по метаданным пакетов. Модуль компилируется против них, а во время работы использует библиотеки уже запущенного клиента Pilot.
- `Microsoft.Windows.SDK.Contracts` 10.0.19041.1 (описания типов Windows для рендера страниц PDF): условия [Windows SDK](https://aka.ms/WinSDKLicenseURL), © Microsoft Corporation. Пакет даёт только описания типов для компиляции.
- `Newtonsoft.Json` в модуле клиента: берётся из клиента Pilot, в архив не копируется.

## Обновление модуля

Код в `src/PilotIntelligentChat.Plugin/Update` и тесты обновления адаптированы из [PilotOpenTools/PilotLookUp](https://github.com/PilotOpenTools/PilotLookUp/tree/97839ac27fcb9992a11af74b52805ee9c85f4fb2/src/Update), Apache License 2.0 (см. LICENSE). Изменены привязка к продукту и объекту модуля, проверка подтверждённого релиза, установка и интеграция в чат.
