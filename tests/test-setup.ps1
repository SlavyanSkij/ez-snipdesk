param([string]$Release = (Join-Path $PSScriptRoot '..\bin\release'))
$ErrorActionPreference = 'Stop'
$root = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid().ToString()))).FullName
$setup = [Reflection.Assembly]::LoadFile((Resolve-Path "$Release\EZ.SnipDesk.Setup.v1.0.exe").Path)
$install = $setup.GetType('Setup').GetMethod('Install',[Reflection.BindingFlags]'NonPublic,Static')
$expected = (Get-FileHash "$Release\EZ.SnipDesk.v1.0.exe").Hash
foreach ($pass in 1,2) {
    $target = $install.Invoke($null, @($root,$root))
    if ((Get-FileHash $target).Hash -ne $expected) { throw 'Payload mismatch' }
    $link = (New-Object -ComObject WScript.Shell).CreateShortcut("$root\EZ SnipDesk.lnk")
    if ($link.TargetPath -ne $target -or $link.Arguments) { throw 'Bad shortcut' }
}
if ((Get-FileHash "$target.bak").Hash -ne $expected) { throw 'Backup mismatch' }
'Setup, shortcut and reinstall passed'
