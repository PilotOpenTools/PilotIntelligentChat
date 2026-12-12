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

# Модуль клиента: одна ext2-сборка, мост для внешних движков в подпапке bridge, лицензия и уведомления о сторонних компонентах
$out = Join-Path $root 'src/PilotIntelligentChat.Plugin/bin/Release/net48'
$stage = Join-Path $artifacts 'stage/PilotIntelligentChat'
New-Item -ItemType Directory -Force -Path (Join-Path $stage 'bridge') | Out-Null
Copy-Item (Join-Path $out 'PilotIntelligentChat.ext2.dll') $stage
Copy-Item (Join-Path $out 'PilotIntelligentChat.ext2.pdb') $stage -ErrorAction SilentlyContinue
Copy-Item (Join-Path $out 'bridge/*') (Join-Path $stage 'bridge')
Copy-Item LICENSE, THIRD-PARTY-NOTICES.md $stage
Copy-Item licenses (Join-Path $stage 'licenses') -Recurse
Get-ChildItem -Recurse $stage | Where-Object { -not $_.PSIsContainer } | Select-Object FullName, Length | Format-Table -AutoSize
Compress-Archive -Path $stage -DestinationPath (Join-Path $artifacts "PilotIntelligentChat-module-$version.zip") -Force
Remove-Item (Join-Path $artifacts 'stage') -Recurse -Force

# Контрольные суммы всех файлов релиза
$sums = Get-ChildItem $artifacts -File | Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | Sort-Object Name |
    ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }
Set-Content -LiteralPath (Join-Path $artifacts 'SHA256SUMS.txt') -Value $sums -Encoding ascii
Get-ChildItem $artifacts | Select-Object Name, Length | Format-Table -AutoSize
