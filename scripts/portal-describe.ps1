<#
.SYNOPSIS
    Reports what is actually on the נט המשפט portal pages.

.DESCRIPTION
    The portal serves everything the SOAP API refuses — pleas, hearings, the document
    bucket — plus things the API has no operation for at all: cross-case hearings, a
    judge's calendar, and the list of your own cases.

    Reading it means driving ASP.NET WebForms and ag-Grid, and extraction written against
    a page nobody has inspected is guesswork. The browser extension that reads these same
    grids carries fallbacks at every step and an explicit "page-shape-lost" state, which is
    what guessing costs. This walks the pages once and records their real structure —
    grids, headers, row counts, postback targets — so the parsing built next is written
    against what is there.

    It is also the quickest way to re-check the pages after נט המשפט changes something,
    which is the standing risk of this whole route.

    You will be asked for the smart-card PIN once, near the start. The prompt tends to
    open behind other windows, so this script raises and flashes it.

.EXAMPLE
    .\scripts\portal-describe.ps1

.EXAMPLE
    .\scripts\portal-describe.ps1 -Paths '/Ngcs.Web.Secured/Calendar/CalendarSittingCase.aspx'
#>
[CmdletBinding()]
param(
    [string[]]$Paths = @(
        '/Ngcs.Web.Secured/HomePage.aspx',
        '/Ngcs.Web.Secured/PersonalAreaPage.aspx',
        '/Ngcs.Web.Secured/Calendar/CalendarSittingDay.aspx',
        '/Ngcs.Web.Secured/DownloadDocuments.aspx'
    ),

    [int]$TimeoutSeconds = 600
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

# Deliberately under TEMP and not the repo: Start-Process -ArgumentList joins its array
# without quoting, so a path containing a space (this repo lives under "CLAUDE CODE")
# splits into two arguments and the report lands somewhere nobody thinks to look.
$outDir = Join-Path $env:TEMP 'ahabal-portal'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$out = Join-Path $outDir 'describe.json'
$log = Join-Path $outDir 'describe.log'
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

Write-Host "סורק $($Paths.Count) דפים בפורטל." -ForegroundColor Cyan
Write-Host "תתבקשו להזין PIN פעם אחת. החלון יוקפץ לחזית אוטומטית.`n" -ForegroundColor Yellow

$proc = Start-Process -FilePath $exe -ArgumentList (@('--portal-describe', $out) + $Paths) -PassThru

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
    Write-Host "`nהדוח נכתב ל:" -ForegroundColor Green
    Write-Host "  $out"
    Write-Host "`nשלחו אותו כדי שאבנה את החילוץ מול המבנה האמיתי."
} else {
    Write-Host "`nלא נוצר דוח. הלוג: $log" -ForegroundColor Red
}
