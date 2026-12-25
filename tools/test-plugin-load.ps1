# Windows PowerShell 5.1 (.NET Framework), in a fresh process without the plugin's bin directory.
param([Parameter(Mandatory)][string]$ModuleDir)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.ComponentModel.Composition

# Only preload the assemblies normally provided by Pilot.
$sdk = Join-Path $PSScriptRoot '../tests/PilotIntelligentChat.UiPreview/bin/Release/net48'
foreach ($name in 'Ascon.Pilot.SDK.Common.dll', 'Ascon.Pilot.SDK.dll', 'Newtonsoft.Json.dll') {
    $path = (Resolve-Path (Join-Path $sdk $name)).Path
    [void][Reflection.Assembly]::LoadFrom($path)
}

$dll = (Resolve-Path (Join-Path $ModuleDir 'PilotIntelligentChat.ext2.dll')).Path
$plugin = [Reflection.Assembly]::LoadFrom($dll)
$catalog = New-Object System.ComponentModel.Composition.Hosting.AssemblyCatalog($plugin)
try {
    $parts = @($catalog.Parts)
    $menu = $parts | Where-Object {
        [System.ComponentModel.Composition.ReflectionModel.ReflectionModelServices]::GetPartType($_).Value.FullName -eq 'PilotIntelligentChat.Plugin.Entry.ChatMainMenu'
    }
    if ($menu.ExportDefinitions.ContractName -notcontains 'Ascon.Pilot.SDK.Menu.IMenu(Ascon.Pilot.SDK.MainViewContext)') {
        throw 'ChatMainMenu was not exported by MEF'
    }
    foreach ($name in 'PilotIntelligentChat.Jint', 'PilotIntelligentChat.Acornima') {
        $reference = $plugin.GetReferencedAssemblies() | Where-Object Name -eq $name
        $path = (Resolve-Path (Join-Path $ModuleDir "$name.dll")).Path
        if ([Reflection.AssemblyName]::GetAssemblyName($path).FullName -ne $reference.FullName) {
            throw "Incorrect assembly version for $name"
        }
    }
    Write-Host "MEF OK: ChatMainMenu ($($parts.Count) parts)"
}
catch {
    $cause = $_.Exception.GetBaseException()
    if ($cause -is [Reflection.ReflectionTypeLoadException]) {
        $cause.LoaderExceptions | ForEach-Object { Write-Warning $_.Message }
    }
    throw
}
finally {
    $catalog.Dispose()
}
