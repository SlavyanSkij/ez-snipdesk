param([switch]$Ocr)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$dir = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP ('snipdesk-ui-' + [guid]::NewGuid()))).FullName
Write-Output $dir
$sources = (Get-ChildItem (Join-Path $root 'src') -Filter '*.cs').FullName
foreach ($test in 'ShotTests','DeliveryTests','HistoryFormTests','HistoryStoreTests','PreferencesTests','EditorTests','TextModelTests','InlineTextTests','CaptionPaintTests','OverlayPaintTests','ScrollingTests','ScrollJoinerTests','WindowCaptureTests','GraphicsCaptureTests','TrayTests','UpdateNotificationsTests') {
    $runner = Join-Path $dir ($test + '.exe')
    & $compiler /nologo /optimize+ "/main:$test" /reference:System.Net.Http.dll /reference:System.Runtime.Serialization.dll "/out:$runner" @sources (Join-Path $PSScriptRoot ($test + '.cs'))
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed for $test" }
    $options = @()
    if ($Ocr -and $test -eq 'ShotTests') { $options += '-Ocr' }
    & $runner $dir @options
    if ($LASTEXITCODE -ne 0) { throw "$test failed" }
}
