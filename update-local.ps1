# Compile first. Replace only the working copy from this checkout.
$ErrorActionPreference = 'Stop'
$working = Join-Path $PSScriptRoot 'bin\local-1.0'
$target = Join-Path $working 'EZ SnipDesk.exe'
$staging = Join-Path $PSScriptRoot ('bin\staging-' + [guid]::NewGuid())
& (Join-Path $PSScriptRoot 'build.ps1') -OutputDirectory $staging | Out-Host
$candidate = Join-Path $staging 'EZ SnipDesk.exe'
$hash = (Get-FileHash -LiteralPath $candidate).Hash
New-Item -ItemType Directory -Force -Path $working | Out-Null
if (-not ('SnipDeskLocalRestart' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class SnipDeskLocalRestart
{
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")]
    static extern bool PostThreadMessage(uint tid, uint msg, IntPtr w, IntPtr l);
    public static uint ThreadFor(uint process)
    {
        IntPtr next = IntPtr.Zero;
        while ((next = FindWindowEx(new IntPtr(-3), next, null, "EasyScreenHotkeys")) != IntPtr.Zero)
        {
            uint pid;
            uint thread = GetWindowThreadProcessId(next, out pid);
            if (pid == process) return thread;
        }
        return 0;
    }
    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    public static bool Quit(uint process, bool legacy)
    {
        if (!legacy)
        {
            IntPtr next = IntPtr.Zero;
            while ((next = FindWindowEx(new IntPtr(-3), next, null, "EasyScreenHotkeys")) != IntPtr.Zero)
            {
                uint pid;
                GetWindowThreadProcessId(next, out pid);
                if (pid == process) return PostMessage(next, 0x8051, IntPtr.Zero, IntPtr.Zero);
            }
            return false;
        }
        uint thread = ThreadFor(process);
        return thread != 0 && PostThreadMessage(thread, 0x0012, IntPtr.Zero, IntPtr.Zero);
    }
}
"@
}
function Start-SnipDeskWorkingCopy {
    $app = Start-Process -FilePath $target -WorkingDirectory $working -WindowStyle Hidden -PassThru
    for ($i = 0; $i -lt 50; $i++) {
        Start-Sleep -Milliseconds 150
        if ($app.HasExited) { throw 'SnipDesk exited on startup.' }
        if ([SnipDeskLocalRestart]::ThreadFor($app.Id) -ne 0) {
            Start-Sleep -Milliseconds 500
            if (!$app.HasExited) { return $app }
        }
    }
    throw 'The hotkey window did not appear. Inspect the running copy.'
}
$running = @(Get-Process -Name 'EZ SnipDesk' -ErrorAction SilentlyContinue)
if ($running.Count -gt 1 -or ($running.Count -and $running[0].Path -ne $target)) {
    throw 'Another SnipDesk copy is active. No program was closed.'
}
if (!$running.Count -and (Test-Path -LiteralPath $target)) {
    # An isolated build session may not enumerate the desktop tray process.
    # File.Replace alone can succeed even while the old image remains mapped.
    try {
        $probe = [IO.File]::Open($target, 'Open', 'ReadWrite', 'None')
        $probe.Dispose()
    } catch {
        throw 'Working EXE is in use or inaccessible. Exit SnipDesk from its tray before updating.'
    }
}
if ($running.Count) {
    $old = $running[0]
    if ($old.MainWindowHandle -ne 0) { throw 'Close open SnipDesk windows before replacing the EXE.' }
    $legacy = [Reflection.AssemblyName]::GetAssemblyName($target).Version -lt [version]'1.1.0.0'
    if (![SnipDeskLocalRestart]::Quit($old.Id, $legacy) -or !$old.WaitForExit(15000)) {
        throw 'SnipDesk did not exit normally. Working copy unchanged.'
    }
}
$backup = Join-Path $working ('previous-' + [guid]::NewGuid() + '.bak')
try {
    if (Test-Path -LiteralPath $target) { [IO.File]::Replace($candidate, $target, $backup) }
    else { [IO.File]::Move($candidate, $target) }
    if ((Get-FileHash -LiteralPath $target).Hash -ne $hash) { throw 'Working EXE hash mismatch.' }
    if (Test-Path -LiteralPath $backup) { Write-Output "Backup: $backup" }
    $new = Start-SnipDeskWorkingCopy
    Write-Output ("Running PID {0} / SHA256 {1}" -f $new.Id, $hash)
} catch {
    if (!(Get-Process -Name 'EZ SnipDesk' -ErrorAction SilentlyContinue)) {
        if (Test-Path -LiteralPath $backup) { [IO.File]::Replace($backup, $target, (Join-Path $staging 'failed.bak')) }
        if ($running.Count -and (Test-Path -LiteralPath $target)) { Start-SnipDeskWorkingCopy | Out-Null }
    }
    throw
}
