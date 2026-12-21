param([switch]$PublicCandidate)
$ErrorActionPreference = 'Stop'
$dir = Join-Path $PSScriptRoot 'bin\release'
& (Join-Path $PSScriptRoot 'build.ps1') -OutputDirectory $dir
$app = Join-Path $dir 'EZ SnipDesk.exe'
$assemblyVersion = [Reflection.AssemblyName]::GetAssemblyName($app).Version
$version = $assemblyVersion.ToString(2)
$manifest = [xml](Get-Content -Raw (Join-Path $PSScriptRoot 'src\EZSnipDesk.manifest'))
$history = [regex]::Matches([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'CHANGELOG.md')), '(?m)^## (\d+\.\d+)(?=\s|$)')
if ($history.Count -lt 2 -or $history[0].Groups[1].Value -ne $version -or
    $assemblyVersion.ToString() -ne "$version.0.0" -or
    $manifest.assembly.assemblyIdentity.version -ne "$version.0.0") { throw 'Version mismatch in manifest, assembly or changelog.' }
foreach ($entry in ($history | Select-Object -Skip 1)) {
    if ([version]$entry.Groups[1].Value -ge [version]$version) { throw 'Increase the release version.' }
}
function Test-SnipDeskVersion([string]$Path) {
    $metadata = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    if ($metadata.ProductVersion -ne $version -or $metadata.FileVersion -ne "$version.0.0" -or
        [Reflection.AssemblyName]::GetAssemblyName($Path).Version -ne $assemblyVersion) { throw "Version mismatch: $Path" }
}
Test-SnipDeskVersion $app
if ($PublicCandidate) {
    # Read-only preflight. Do not reuse a version even if local tags are stale.
    $tags = @(git -C $PSScriptRoot ls-remote --tags --refs https://github.com/SlavyanSkij/ez-snipdesk.git)
    if ($LASTEXITCODE -ne 0 -or !$tags.Count) { throw 'Cannot verify published versions.' }
    foreach ($line in $tags) {
        if ($line -match 'refs/tags/v?(\d+\.\d+(?:\.\d+){0,2})$' -and [version]$Matches[1] -ge [version]$version) {
            throw 'Tag already published or newer version exists. Increase the release version.'
        }
    }
}
$portable = Join-Path $dir "EZ.SnipDesk.v$version.exe"
$setup = Join-Path $dir "EZ.SnipDesk.Setup.v$version.exe"
Copy-Item -LiteralPath $app -Destination $portable
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /reference:Microsoft.CSharp.dll "/resource:$app,Payload" "/win32icon:$PSScriptRoot\assets\ez-snipdesk.ico" "/win32manifest:$PSScriptRoot\src\EZSnipDesk.manifest" "/out:$setup" "$PSScriptRoot\installer\Setup.cs"
if ($LASTEXITCODE -ne 0) { throw 'Setup build failed' }
Test-SnipDeskVersion $setup
Test-SnipDeskVersion $portable
Get-FileHash -LiteralPath $portable,$setup | ForEach-Object {
    $_.Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($_.Path)
} | Set-Content (Join-Path $dir 'SHA256SUMS.txt') -Encoding ascii
