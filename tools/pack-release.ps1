# Собирает файлы релиза в artifacts/: архив модуля, пакет контракта и контрольные суммы.
# Решение должно быть уже собрано в Release: dotnet build PilotIntelligentChat.sln -c Release
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$props = [xml](Get-Content -LiteralPath Directory.Build.props -Raw)
$version = $props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText

$artifacts = Join-Path $root 'artifacts'
if (Test-Path $artifacts) { Remove-Item $artifacts -Recurse -Force }
New-Item -ItemType Directory -Force -Path $artifacts | Out-Null

# Пакет с исходниками контракта для сторонних модулей
dotnet pack src/PilotIntelligentChat.Contracts/PilotIntelligentChat.Contracts.csproj -c Release --no-build -nologo -o $artifacts
if ($LASTEXITCODE -ne 0) { throw "dotnet pack завершился с кодом $LASTEXITCODE" }

# Модуль клиента, как архив PilotLookUp.zip: файлы лежат прямо в корне архива, без внешней папки и без .pdb.
# Такой архив можно распаковать в папку Development клиента или выбрать при загрузке расширения на сервер.
# MEF требуется Jint до запуска загрузчика встроенных библиотек чата.
$out = Join-Path $root 'src/PilotIntelligentChat.Plugin/bin/Release/net48'
$stage = Join-Path $artifacts 'stage'
New-Item -ItemType Directory -Force -Path (Join-Path $stage 'bridge') | Out-Null
foreach ($name in 'PilotIntelligentChat.ext2.dll', 'PilotIntelligentChat.Jint.dll', 'PilotIntelligentChat.Acornima.dll') {
    Copy-Item (Join-Path $out $name) $stage
}
Copy-Item (Join-Path $out 'bridge/*') (Join-Path $stage 'bridge') -Exclude *.pdb
Copy-Item LICENSE, THIRD-PARTY-NOTICES.md $stage
Copy-Item licenses (Join-Path $stage 'licenses') -Recurse
Get-ChildItem -Recurse $stage | Where-Object { -not $_.PSIsContainer } | Select-Object FullName, Length | Format-Table -AutoSize

# Отдельный процесс .NET Framework без зависимостей из bin плагина, как при первом запуске Pilot.
if ($env:OS -eq 'Windows_NT') {
    powershell.exe -NoProfile -NonInteractive -File "$PSScriptRoot/test-plugin-load.ps1" -ModuleDir $stage
    if ($LASTEXITCODE -ne 0) { throw 'MEF не смог загрузить меню чата из файлов релиза' }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipPath = Join-Path $artifacts 'PilotIntelligentChat.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item $stage -Recurse -Force

# Проверка архива: версия сборки равна Version, сборка лежит в корне, нет .pdb и обратных слэшей в путях
$dllVersion = [Reflection.AssemblyName]::GetAssemblyName((Resolve-Path (Join-Path $out 'PilotIntelligentChat.ext2.dll'))).Version.ToString()
$expected = ($version -replace '-.*$', '') + '.0'
if ($dllVersion -ne $expected) { throw "Версия PilotIntelligentChat.ext2.dll $dllVersion, ожидалась $expected (Version $version)" }
$zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
$entries = @($zip.Entries | ForEach-Object { $_.FullName })
$zip.Dispose()
$entries | ForEach-Object { Write-Host $_ }
if ('PilotIntelligentChat.ext2.dll' -notin $entries) { throw 'В корне архива нет PilotIntelligentChat.ext2.dll' }
if ('bridge/nic-bridge.exe' -notin $entries) { throw 'В архиве нет bridge/nic-bridge.exe' }
if (@($entries | Where-Object { $_ -like '*.pdb' }).Count -gt 0) { throw 'В архив попали .pdb' }
if (@($entries | Where-Object { $_ -like '*\*' }).Count -gt 0) { throw 'В путях архива есть обратные слэши' }

# Контрольные суммы всех файлов релиза
$sums = Get-ChildItem $artifacts -File | Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | Sort-Object Name |
    ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }
Set-Content -LiteralPath (Join-Path $artifacts 'SHA256SUMS.txt') -Value $sums -Encoding ascii
Get-ChildItem $artifacts | Select-Object Name, Length | Format-Table -AutoSize
