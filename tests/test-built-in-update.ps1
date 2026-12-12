param([switch]$VerifyGitHub)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$temp = Join-Path ([IO.Path]::GetTempPath()) ('snipdesk-updater-tests-' + [guid]::NewGuid().ToString('N'))
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$flags = @('/nologo', '/reference:System.Net.Http.dll', '/reference:System.Runtime.Serialization.dll')

function Build-Fixture($version, $fixture, $startupDefine) {
    $directory = (New-Item -ItemType Directory -Path (Join-Path $temp $fixture)).FullName
    $app = Join-Path $directory 'EZ SnipDesk.exe'
    $assetName = 'EZ.SnipDesk.v{0}.exe' -f ([version]$version).ToString(2)
    $program = Join-Path $directory 'Program.cs'
    $manifest = Join-Path $directory 'test.manifest'
    $source = [IO.File]::ReadAllText((Join-Path $root 'src\Program.cs')) -replace '(Assembly(?:File|Informational)?Version\(")[\d.]+',('$' + '{1}' + $version)
    [IO.File]::WriteAllText($program, $source, [Text.Encoding]::UTF8)
    $sourceManifest = Get-Content -Raw (Join-Path $root 'src\EZSnipDesk.manifest')
    [IO.File]::WriteAllText($manifest, ($sourceManifest -replace '(assemblyIdentity version=")[\d.]+', ('$' + '{1}' + $version)))
    $options = $flags + @('/target:winexe', '/main:UpdateFixture', "/out:$app", "/win32manifest:$manifest")
    if ($startupDefine) { $options += "/define:$startupDefine" }
    & $compiler @options @common $program (Join-Path $PSScriptRoot 'UpdateFixture.cs') | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Fixture compilation failed.' }
    Rename-Item -LiteralPath $app -NewName $assetName -PassThru | Select-Object -ExpandProperty FullName
}

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    $acl = New-Object Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    $inherit = [Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit'
    $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule(
        $identity.User, 'FullControl', $inherit, 'None', 'Allow')))
    [IO.Directory]::CreateDirectory($temp, $acl) | Out-Null
}
finally { $identity.Dispose() }
Write-Host "Test files: $temp"
$isolatedInstall = Join-Path $temp 'UpdateInstallation.cs'
$sourceInstall = [IO.File]::ReadAllText((Join-Path $root 'src\UpdateInstallation.cs'))
[IO.File]::WriteAllText($isolatedInstall, $sourceInstall.Replace('ScreenClip.3BDC12', ('ScreenClip.Test.' + [guid]::NewGuid())), [Text.Encoding]::UTF8)
$common = @(Get-ChildItem (Join-Path $root 'src') -Filter '*.cs' |
    Where-Object Name -NotIn 'Program.cs','UpdateInstallation.cs' | ForEach-Object FullName) + @($isolatedInstall)
$old = Build-Fixture '0.11.0.0' 'old'
$new = Build-Fixture '0.12.0.0' 'new'
$broken = Build-Fixture '0.12.0.0' 'broken' 'REJECT_START'
$stalled = Build-Fixture '0.12.0.0' 'stalled' 'STALL_START'
$runner = Join-Path $temp 'BuiltInUpdateTests.exe'
$testSources = @('BuiltInUpdateTests.cs', 'UpdateNetworkTests.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
& $compiler @flags "/out:$runner" /main:BuiltInUpdateTests @common (Join-Path $root 'src\Program.cs') @testSources
if ($LASTEXITCODE -ne 0) { throw 'Tests compilation failed.' }
$network = @()
if ($VerifyGitHub) { $network += "--verify-github" }
& $runner $old $new $broken $stalled $temp @network
if ($LASTEXITCODE -ne 0) { throw 'Built-in update tests failed.' }
