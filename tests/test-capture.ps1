param([switch]$Synthetic)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$testDir = Join-Path $env:TEMP ('snipdesk-capture-tests-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $testDir | Out-Null
$runner = Join-Path $testDir 'CaptureTests.exe'
$sources = (Get-ChildItem (Join-Path $root 'src') -Filter '*.cs').FullName
$manifest = Join-Path $root 'src\EZSnipDesk.manifest'
& $compiler /nologo /main:CaptureTests /reference:System.Net.Http.dll /reference:System.Runtime.Serialization.dll "/win32manifest:$manifest" "/out:$runner" @sources (Join-Path $PSScriptRoot 'CaptureTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Capture test compilation failed.' }
if ($Synthetic) { & $runner --synthetic }
else { & $runner }
if ($LASTEXITCODE -ne 0) { throw 'Capture tests failed.' }
