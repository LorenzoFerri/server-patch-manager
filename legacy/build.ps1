$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (!(Test-Path -LiteralPath $vswhere)) { throw 'Visual Studio Installer is required.' }
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if ($LASTEXITCODE -ne 0 -or !$vs) { throw 'Install the Visual C++ x86/x64 build tools.' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvarsall.bat'
$work = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\legacy'
New-Item -ItemType Directory -Path $work -Force | Out-Null

# Run vcvars, cl and dumpbin in one shell so the build environment stays local.
$commands = @'
@echo off
call "%~1" x86
if errorlevel 1 exit /b 1
cd /d "%~dp0"
cl /nologo /std:c++17 /EHsc /MT /O2 /W4 /wd4996 /utf-8 ^
  /DWIN32_LEAN_AND_MEAN /DNOMINMAX /DUNICODE /D_UNICODE /D_WIN32_WINNT=0x0600 /DWINVER=0x0600 ^
  ..\..\legacy\*.cpp /Fe"..\ServerPatchLegacyAudit.exe" /link ^
  /SUBSYSTEM:WINDOWS,6.00 /MACHINE:X86 /MANIFEST:EMBED /MANIFESTINPUT:..\..\legacy\app.manifest /MANIFESTUAC:NO ^
  user32.lib shell32.lib advapi32.lib netapi32.lib ole32.lib oleaut32.lib uuid.lib gdi32.lib
if errorlevel 1 exit /b 1
dumpbin /nologo /imports ..\ServerPatchLegacyAudit.exe > imports.txt
exit /b %errorlevel%
'@

Push-Location -LiteralPath $work
try {
    Set-Content -LiteralPath 'compile.cmd' -Value ($commands -replace '\r?\n', "`r`n") -Encoding Ascii
    & $env:ComSpec /d /c .\compile.cmd $vcvars
    if ($LASTEXITCODE -ne 0) { throw 'Native audit build or import inspection failed.' }
    $imports = Get-Content -Raw -LiteralPath 'imports.txt'
    if ($imports -notmatch 'kernel32\.dll' -or
        $imports -match '(?im)^\s*(vcruntime|msvcp|msvcr|ucrtbase|api-ms-win-crt-)[\w.-]*\.dll\s*$') {
        throw 'Missing system imports or unexpected shared C++ runtime. Check artifacts\legacy\imports.txt.'
    }
    Write-Host 'Built artifacts\ServerPatchLegacyAudit.exe with a static C++ runtime.'
}
finally { Pop-Location }
