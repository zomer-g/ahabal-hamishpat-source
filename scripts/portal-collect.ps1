<#
.SYNOPSIS
    Collects from the נט המשפט portal what the API cannot give: the case list with case
    names, hearings across all cases, and a judge's sitting day.

.DESCRIPTION
    None of these three exists as a SOAP operation. The portal has all of them, and the
    only way in is a real browser — the WAF resets a plain HttpClient — so the app drives
    WebView2 with the smart-card certificate.

    Navigation is fixed by how the portal works: deep pages do not open by URL (asking for
    CalendarSittingDay.aspx directly returns a page titled "שגיאה"), so every collection
    starts at the personal area and clicks its way in via __doPostBack.

    You will be asked for the smart-card PIN once, near the start. The prompt tends to open
    behind other windows, so this script raises and flashes it.

.EXAMPLE
    .\scripts\portal-collect.ps1
#>
[CmdletBinding()]
param(
    [int]$TimeoutSeconds = 900
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

# Deliberately under TEMP and not the repo: Start-Process -ArgumentList joins its array
# without quoting, so a path containing a space (this repo lives under "CLAUDE CODE")
# splits into two arguments and the output lands somewhere nobody thinks to look.
$outDir = Join-Path $env:TEMP 'ahabal-portal'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$out = Join-Path $outDir 'collect.json'
$log = Join-Path $outDir 'collect.log'
Remove-Item -LiteralPath $out, $log -Force -ErrorAction SilentlyContinue

$exe = Join-Path $env:LOCALAPPDATA 'Programs\Ahabal\AhabalHaMishpat.exe'
if (-not (Test-Path -LiteralPath $exe)) {
    throw "התוכנה אינה מותקנת. הריצו קודם: .\scripts\install-local.ps1"
}

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public class PinWatcher {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] public static extern bool FlashWindow(IntPtr h, bool i);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, StringBuilder s, int m);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr p);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int m);
    public delegate bool EnumProc(IntPtr h, IntPtr p);

    // The smart-card PIN prompt is Windows' modern credential UI, hosted by
    // CredentialUIBroker: class "Credential Dialog Xaml Host", title "Windows Security".
    // It is NOT a classic #32770 dialog. Filtering on that class is why this watcher
    // silently matched nothing on every run until the window was actually traced.
    public static IntPtr Find() {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr h, IntPtr p) {
            if (!IsWindowVisible(h)) return true;
            var cls = new StringBuilder(64);
            GetClassName(h, cls, cls.Capacity);
            var c = cls.ToString();
            var isCredentialUi = c.IndexOf("Credential Dialog", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!isCredentialUi && c != "#32770") return true;
            var t = new StringBuilder(256);
            GetWindowText(h, t, t.Capacity);
            var s = t.ToString();
            if (s.IndexOf("PIN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Smart", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("Security", StringComparison.OrdinalIgnoreCase) >= 0 ||
                isCredentialUi || s.Contains("כרטיס") || s.Contains("אבטחה") || s.Contains("קוד")) {
                found = h;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
'@

Write-Host "אוסף מהפורטל: התיקים שלי, הדיונים שלי, יומן שופט." -ForegroundColor Cyan
Write-Host "תתבקשו להזין PIN פעם אחת. החלון יוקפץ לחזית אוטומטית.`n" -ForegroundColor Yellow

$proc = Start-Process -FilePath $exe -ArgumentList @('--portal-collect', $out) -PassThru

$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
$raised = $false
$lastLogLength = 0

while ((Get-Date) -lt $deadline -and -not $proc.HasExited) {
    $dialog = [PinWatcher]::Find()
    if ($dialog -ne [IntPtr]::Zero) {
        if (-not $raised) {
            Write-Host ">>> חלון PIN — הזינו את הקוד <<<" -ForegroundColor Green
            $raised = $true
        }
        [PinWatcher]::ShowWindow($dialog, 9) | Out-Null
        [PinWatcher]::SetForegroundWindow($dialog) | Out-Null
        [PinWatcher]::FlashWindow($dialog, $true) | Out-Null
    }

    # Echo the app's own log as it grows, so a long run is visibly progressing rather
    # than apparently hung.
    if (Test-Path -LiteralPath $log) {
        $content = Get-Content -LiteralPath $log -Encoding UTF8 -Raw
        if ($content.Length -gt $lastLogLength) {
            Write-Host $content.Substring($lastLogLength).TrimEnd()
            $lastLogLength = $content.Length
        }
    }

    Start-Sleep -Milliseconds 500
}

if (-not $proc.HasExited) {
    $proc | Stop-Process -Force
    Write-Host "`nפג הזמן. אם לא הופיע חלון PIN, ודאו שהכרטיס בקורא." -ForegroundColor Red
}

if (Test-Path -LiteralPath $out) {
    Write-Host "`nהתוצאה נכתבה ל:" -ForegroundColor Green
    Write-Host "  $out"
} else {
    Write-Host "`nלא נוצרה תוצאה. הלוג: $log" -ForegroundColor Red
}
