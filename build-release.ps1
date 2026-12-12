$ErrorActionPreference = 'Stop'
$dir = Join-Path $PSScriptRoot 'bin\release'
& (Join-Path $PSScriptRoot 'build.ps1') -OutputDirectory $dir
$app = Join-Path $dir 'EZ SnipDesk.exe'
$version = [Reflection.AssemblyName]::GetAssemblyName($app).Version.ToString(2)
$portable = Join-Path $dir "EZ.SnipDesk.v$version.exe"
$setup = Join-Path $dir "EZ.SnipDesk.Setup.v$version.exe"
Copy-Item -LiteralPath $app -Destination $portable
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /reference:Microsoft.CSharp.dll "/resource:$app,Payload" "/win32icon:$PSScriptRoot\assets\ez-snipdesk.ico" "/win32manifest:$PSScriptRoot\src\EZSnipDesk.manifest" "/out:$setup" "$PSScriptRoot\installer\Setup.cs"
if ($LASTEXITCODE -ne 0) { throw 'Setup build failed' }
if ([Reflection.AssemblyName]::GetAssemblyName($setup).Version -ne [Reflection.AssemblyName]::GetAssemblyName($app).Version) { throw 'Setup version mismatch' }
Get-FileHash -LiteralPath $portable,$setup | ForEach-Object {
    $_.Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($_.Path)
} | Set-Content (Join-Path $dir 'SHA256SUMS.txt') -Encoding ascii
