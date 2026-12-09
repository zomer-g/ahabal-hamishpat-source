<#
.SYNOPSIS
    Runs the live smoke test and forces the smart-card PIN dialog to the foreground.

.DESCRIPTION
    The card's key provider raises the PIN dialog from a background test process, so
    Windows does not give it focus and it opens behind whatever the user is looking at.
    Missing it costs a full run: the card never signs, and the failure surfaces minutes
    later as a network error.

    This watches for the dialog and brings it forward, so it cannot be missed.

.EXAMPLE
    .\scripts\live-test.ps1 -CaseNumber 55001-09-25
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$CaseNumber,

    [int]$WatchSeconds = 180,

    # The archive test downloads every document in the case. Minutes, not seconds.
    [switch]$Archive,

    # Asks whether the card certificate also opens the web portal.
    [switch]$Portal
)

$ErrorActionPreference = 'Stop'

# Without this the console renders Hebrew output as mojibake, which makes the server's
# own error text — the most useful thing in a failed run — unreadable.
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$OutputEncoding = [Text.Encoding]::UTF8
$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo

$env:Path += ";$env:LOCALAPPDATA\Microsoft\dotnet"
$env:DOTNET_NOLOGO = '1'
$env:AHABAL_LIVE = '1'
$env:AHABAL_CASE = $CaseNumber

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public class DialogWatcher {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool FlashWindow(IntPtr h, bool invert);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, StringBuilder s, int max);

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr p);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
    public delegate bool EnumProc(IntPtr h, IntPtr p);

    // The smart-card PIN prompt is Windows' modern credential UI, hosted by
    // CredentialUIBroker: class "Credential Dialog Xaml Host", title "Windows Security".
    // It is NOT a classic #32770 dialog. Filtering on that class is why this watcher
    // silently matched nothing on every run until the window was actually traced.
    public static IntPtr FindDialog() {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr h, IntPtr p) {
            if (!IsWindowVisible(h)) return true;
            var cls = new StringBuilder(64);
            GetClassName(h, cls, cls.Capacity);
            var c = cls.ToString();
            var isCredentialUi = c.IndexOf("Credential Dialog", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!isCredentialUi && c != "#32770") return true;
            var title = new StringBuilder(256);
            GetWindowText(h, title, title.Capacity);
            var t = title.ToString();
            if (t.IndexOf("PIN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                t.IndexOf("Smart", StringComparison.OrdinalIgnoreCase) >= 0 ||
                t.IndexOf("Security", StringComparison.OrdinalIgnoreCase) >= 0 ||
                t.Contains("כרטיס") || t.Contains("אבטחה") || t.Contains("קוד")) {
                found = h;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
'@

Write-Host "מריץ בדיקה חיה על תיק $CaseNumber" -ForegroundColor Cyan
Write-Host "שומר חלון ה-PIN פעיל — החלון יוקפץ לחזית אוטומטית.`n" -ForegroundColor Yellow

$filter = if ($Portal) { "FullyQualifiedName~LivePortalProbe" }
          elseif ($Archive) { "FullyQualifiedName~LiveArchive" }
          else { "FullyQualifiedName~LiveSmoke" }

$test = Start-Job -ScriptBlock {
    param($repo, $case)
    # Start-Job runs in its own runspace, which does not inherit the parent's console
    # encoding. Without this the Hebrew in the test output is mangled before it ever
    # reaches the log file, and the server's own messages become unreadable.
    [Console]::OutputEncoding = [Text.Encoding]::UTF8
    $OutputEncoding = [Text.Encoding]::UTF8
    $env:DOTNET_CONSOLE_ENCODING = 'utf-8'
    Set-Location $repo
    $env:Path += ";$env:LOCALAPPDATA\Microsoft\dotnet"
    $env:DOTNET_NOLOGO = '1'
    $env:AHABAL_LIVE = '1'
    $env:AHABAL_CASE = $case
    dotnet test Ahabal.slnx --filter $using:filter --logger "console;verbosity=detailed" 2>&1
} -ArgumentList $repo, $CaseNumber

$deadline = (Get-Date).AddSeconds($WatchSeconds)
$raised = $false

while ((Get-Date) -lt $deadline -and $test.State -eq 'Running') {
    $dialog = [DialogWatcher]::FindDialog()
    if ($dialog -ne [IntPtr]::Zero) {
        if (-not $raised) {
            Write-Host ">>> נמצא חלון PIN — מקפיץ לחזית. הזן את הקוד. <<<" -ForegroundColor Green
            $raised = $true
        }
        [DialogWatcher]::ShowWindow($dialog, 9) | Out-Null   # SW_RESTORE
        [DialogWatcher]::SetForegroundWindow($dialog) | Out-Null
        [DialogWatcher]::FlashWindow($dialog, $true) | Out-Null
    }
    Start-Sleep -Milliseconds 400
}

Wait-Job $test | Out-Null
$result = Receive-Job $test
Remove-Job $test

# Written as UTF-8 as well as printed. Console output is at the mercy of whatever
# codepage the caller's pipeline uses, and a Hebrew error message that arrives as
# mojibake is the one thing in a failed run you actually needed to read.
$log = Join-Path $repo "live-test-last-run.log"
$result | Out-File -LiteralPath $log -Encoding utf8
$result
Write-Host "`nהפלט המלא נשמר ב: $log" -ForegroundColor Cyan
