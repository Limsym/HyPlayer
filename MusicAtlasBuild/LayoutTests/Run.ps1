#requires -Version 7.0
param([string]$Output)
$ErrorActionPreference = 'Stop'
if (!$Output) { $Output = Join-Path ([IO.Path]::GetTempPath()) ("HyPlayer-layout-" + [Guid]::NewGuid().ToString('N')) }
if (Test-Path -LiteralPath $Output) {
    if (!(Test-Path -LiteralPath $Output -PathType Container) -or (Get-ChildItem -LiteralPath $Output -Force)) {
        throw 'Choose an empty output directory.'
    }
} else { $null = New-Item -ItemType Directory -Path $Output }
$outDir = (Get-Item -LiteralPath $Output).FullName
$app = (Get-Item -LiteralPath (Join-Path $PSScriptRoot '../../HyPlayer')).FullName
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Visual Studio C++ tools are required.' }
Push-Location -LiteralPath $outDir
try {
    & (Join-Path $vs 'Common7/Tools/Launch-VsDevShell.ps1') -Arch amd64 -HostArch amd64 -SkipAutomaticLocation | Out-Null
    if (Get-Command py -ErrorAction SilentlyContinue) { & py -3 -B "$PSScriptRoot/prepare.py" $app $outDir }
    else { & python -B "$PSScriptRoot/prepare.py" $app $outDir }
    if ($LASTEXITCODE) { throw 'Could not extract XAML' }
    & cl.exe /nologo /std:c++20 /EHsc /bigobj /Od /utf-8 /DUNICODE /D_UNICODE /permissive- "$PSScriptRoot/Layout.cpp" /Fe:Layout.exe /link windowsapp.lib user32.lib /MANIFEST:EMBED "/MANIFESTINPUT:$PSScriptRoot/host.manifest"
    if ($LASTEXITCODE) { throw 'Could not compile native harness' }
    & .\Layout.exe welcome.xaml home.xaml local.xaml *> layout.log
    $rc=$LASTEXITCODE
    Get-Content layout.log | Select-String 'page |measure |Status|OVERFLOW|layout errors|WinRT error'
    if ($rc -or (Get-Content layout.log | Select-String '^measure ').Count -ne 12) { throw 'Layout checks failed' }
    Write-Host "Output $outDir"
} finally { Pop-Location }
