param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'bin'))

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'The .NET Framework compiler was not found. Use 64-bit Windows with .NET Framework 4.8.'
}
$directory = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
$executable = Join-Path $directory 'EZ SnipDesk.exe'
$sources = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' | Sort-Object Name
$arguments = @(
    '/nologo'
    '/target:winexe'
    '/optimize+'
    '/platform:anycpu'
    '/reference:System.Net.Http.dll'
    '/reference:System.Runtime.Serialization.dll'
    ('/win32manifest:' + (Join-Path $PSScriptRoot 'src\EZSnipDesk.manifest'))
    ('/win32icon:' + (Join-Path $PSScriptRoot 'assets\ez-snipdesk.ico'))
    ('/out:' + $executable)
) + $sources.FullName

& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw "Compilation failed with exit code $LASTEXITCODE." }
Write-Output $executable
