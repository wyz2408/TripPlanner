param(
    [string]$InnoCompiler,
    [string]$VcRuntimeDirectory
)
$ErrorActionPreference = 'Stop'
$windowsRoot = Split-Path $PSScriptRoot -Parent
$repoRoot = Split-Path $windowsRoot -Parent
if (!$InnoCompiler) {
    $candidates = @(
        (Join-Path $repoRoot '.local/tools/InnoSetup/ISCC.exe'),
        "${env:ProgramFiles(x86)}/Inno Setup 6/ISCC.exe",
        "$env:LOCALAPPDATA/Programs/Inno Setup 6/ISCC.exe"
    )
    $InnoCompiler = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (!$InnoCompiler -or !(Test-Path -LiteralPath $InnoCompiler)) { throw 'Install Inno Setup 6, or pass -InnoCompiler.' }
if (!$VcRuntimeDirectory) {
    $vswhere = "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe"
    if (Test-Path -LiteralPath $vswhere) {
        $vsRoot = & $vswhere -latest -products '*' -property installationPath
        $VcRuntimeDirectory = Get-ChildItem "$vsRoot/VC/Redist/MSVC/*/x64/Microsoft.VC*.CRT" -Directory |
            Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    }
}
if (!$VcRuntimeDirectory -or !(Test-Path "$VcRuntimeDirectory/vcruntime140.dll")) {
    throw 'Pass -VcRuntimeDirectory pointing to the redistributable x64 Visual C++ CRT folder.'
}
# Always publish to a new directory: never clean or package an existing user workspace.
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$publishDir = Join-Path $windowsRoot "artifacts/installer-stage/$stamp"
$outputDir = Join-Path $windowsRoot 'artifacts/installer'
Push-Location $windowsRoot
try {
    & dotnet publish src/Trip.WinUI/Trip.WinUI.csproj -c Release -r win-x64 --self-contained true -o $publishDir -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) { throw 'Release publish failed.' }
    Copy-Item "$VcRuntimeDirectory/*.dll" $publishDir
    $privateFiles = Get-ChildItem $publishDir -Recurse -File | Where-Object {
        $_.Extension -in '.trip', '.trippack', '.pdb' -or $_.FullName -match '\\(data|projects)\\'
    }
    if ($privateFiles) { throw 'Publish directory contains unexpected user data or debug symbols.' }
    & $InnoCompiler "/DPublishDir=$publishDir" "/DOutputDir=$outputDir" (Join-Path $windowsRoot 'installer/TripPlanner.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
    $installer = Join-Path $outputDir 'TripPlanner-1.0.1-win-x64-Setup.exe'
    Get-FileHash $installer -Algorithm SHA256 | Format-List
    Write-Output "Installer: $installer"
} finally { Pop-Location }
