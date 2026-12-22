#requires -Version 5.1
param(
    [string]$UcrPath = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'UCR'),
    [ValidateRange(1, 50)][int]$IntervalMs = 5,
    [switch]$SelfTest
)
$ErrorActionPreference = 'Stop'

try {
    if (-not $SelfTest -and (Get-Process UCR -ErrorAction SilentlyContinue)) {
        throw 'Close UCR completely (including tray icon) before running the bridge.'
    }

    $directPath = Join-Path $UcrPath 'Providers\SharpDX_DirectInput'
    $sharp = Join-Path $directPath 'SharpDX.dll'
    $direct = Join-Path $directPath 'SharpDX.DirectInput.dll'
    $vigem = Join-Path $UcrPath 'Providers\Core_ViGEm\Nefarius.ViGEmClient.dll'

    foreach ($dll in @($sharp, $direct, $vigem)) {
        if (-not (Test-Path -LiteralPath $dll)) { throw "Required DLL not found: $dll" }
    }
    Add-Type -Path $sharp
    Add-Type -Path $direct
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -AssemblyName System.Drawing

    # Компилируем исходник локально встроенным компилятором .NET Framework.
    $refs = @('System.dll', 'System.Core.dll', 'System.Windows.Forms.dll', 'System.Drawing.dll', $sharp, $direct)
    Add-Type -Path (Join-Path $PSScriptRoot 'DeckJoyBridge.cs') -ReferencedAssemblies $refs

    if ($SelfTest) {
        [DeckJoyBridge.Bridge]::SelfTest($vigem)
        exit 0
    }

    [DeckJoyBridge.Bridge]::Run($vigem, $IntervalMs)
} catch {
    Write-Host 'Bridge error:' -ForegroundColor Red
    Write-Host $_.Exception.ToString()
    exit 1
}
