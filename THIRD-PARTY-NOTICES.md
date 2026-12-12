# Сторонние компоненты

Исходный код PilotIntelligentChat распространяется по лицензии [Apache 2.0](LICENSE). Архив модуля (`PilotIntelligentChat-module-<версия>.zip`) содержит сторонние библиотеки на их собственных условиях. Список составлен по сборкам, которые попадают в архив; лицензия и правообладатель взяты из `.nuspec` пакетов NuGet.

## В файле модуля `PilotIntelligentChat.ext2.dll`

- [NetIntelligentChat](https://github.com/mahach666/NetIntelligentChat) (пакеты `NetIntelligentChat.Core` и `NetIntelligentChat.Sources`): Apache-2.0, автор mahach666. Исходники пакета компилируются в сборку модуля.
- [PdfPig](https://github.com/UglyToad/PdfPig) 0.1.16 (`UglyToad.PdfPig`, `.Core`, `.Fonts`, `.Tokenization`, `.Tokens`, `.DocumentLayoutAnalysis`, `.Package`): Apache-2.0. Сборки вшиты в модуль ресурсами и используются для чтения текста PDF только тогда, когда клиент не нашёл подходящую версию сам.
- Библиотеки совместимости Microsoft, которые нужны PdfPig на .NET Framework: `Microsoft.Bcl.HashCode` 6.0.0, `System.Buffers` 4.6.0, `System.Memory` 4.6.0, `System.Numerics.Vectors` 4.6.0, `System.Runtime.CompilerServices.Unsafe` 6.1.0. Лицензия MIT, © Microsoft Corporation, [licenses/MIT.txt](licenses/MIT.txt). Вшиты так же, как PdfPig.
- Образцы отчётов `.repx` (15 файлов в `src/PilotIntelligentChat.Core/Reports/Samples`) взяты из проекта [PilotMCP](https://github.com/PilotOpenTools/PilotMCP): Apache-2.0.

## В папке `bridge` архива модуля

- `nic-bridge.exe` (мост для внешних движков, часть NetIntelligentChat): Apache-2.0.
- `Newtonsoft.Json.dll` 13.0.3: MIT, © James Newton-King, [licenses/MIT.txt](licenses/MIT.txt).

## Используются при сборке, в архив не входят

- `Ascon.Pilot.SDK` и `Ascon.Pilot.Server.Api` 26.20.0 (ASCON): Apache-2.0 по метаданным пакетов. Модуль компилируется против них, а во время работы использует библиотеки уже запущенного клиента Pilot.
- `Microsoft.Windows.SDK.Contracts` 10.0.19041.1 (описания типов Windows для рендера страниц PDF): условия [Windows SDK](https://aka.ms/WinSDKLicenseURL), © Microsoft Corporation. Пакет даёт только описания типов для компиляции.
- `Newtonsoft.Json` в модуле клиента: берётся из клиента Pilot, в архив не копируется.
