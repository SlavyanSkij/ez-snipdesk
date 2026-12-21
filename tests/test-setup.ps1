param([string]$Release = (Join-Path $PSScriptRoot '..\bin\release'), [string]$Previous)
$ErrorActionPreference = 'Stop'
$root = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid().ToString()))).FullName
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path "$Release\EZ SnipDesk.exe").Path).ProductVersion
$setup = [Reflection.Assembly]::LoadFile((Resolve-Path "$Release\EZ.SnipDesk.Setup.v$version.exe").Path)
$install = $setup.GetType('Setup').GetMethod('Install',[Reflection.BindingFlags]'NonPublic,Static')
$expected = (Get-FileHash "$Release\EZ.SnipDesk.v$version.exe").Hash
if ($Previous) {
    $prior = (Resolve-Path -LiteralPath $Previous).Path
    $priorHash = (Get-FileHash -LiteralPath $prior).Hash
    $destination = Join-Path $root 'Programs\EZ SnipDesk'
    New-Item -ItemType Directory -Path $destination | Out-Null
    Copy-Item -LiteralPath $prior -Destination (Join-Path $destination 'EZ SnipDesk.exe')
    $settings = Join-Path $root 'ScreenClip'
    New-Item -ItemType Directory -Path $settings | Out-Null
    $file = Join-Path $settings 'preferences.json'
    [IO.File]::WriteAllText($file,'{"History":true,"Duration":4,"Limit":10,"Folder":"Pictures","Pattern":"Shot","Format":"PNG"}')
    $settingsHash = (Get-FileHash $file).Hash
}
foreach ($pass in 1,2) {
    $target = $install.Invoke($null, @($root,$root))
    if ($Previous -and $pass -eq 1) {
        if ((Get-FileHash "$target.bak").Hash -ne $priorHash) { throw 'Previous application lost' }
        if ((Get-FileHash $file).Hash -ne $settingsHash) { throw 'Previous preferences changed' }
        Write-Output "Previous EXE backup and unchanged preferences verified for $version"
    }
    if ((Get-FileHash $target).Hash -ne $expected) { throw 'Payload mismatch' }
    $link = (New-Object -ComObject WScript.Shell).CreateShortcut("$root\EZ SnipDesk.lnk")
    if ($link.TargetPath -ne $target -or $link.Arguments) { throw 'Bad shortcut' }
}
if ((Get-FileHash "$target.bak").Hash -ne $expected) { throw 'Backup mismatch' }
'Setup, shortcut and reinstall passed'
