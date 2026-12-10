<#
.SYNOPSIS
    Runs the application with every step written down, optionally from a clean slate.

.DESCRIPTION
    For diagnosing a report that a screen cannot answer — "מלא בלאגן, רק חלק מהתיקים
    סונכרנו" being the one this was written for. A case list shows final states; it cannot
    show which case was attempted, in what order, what each source said, or how long each
    call took. By the time anyone looks, that is gone.

    So this switches on the request trace, launches, and afterwards prints a report of what
    happened to each case. Three logs end up beside each other:

      logs\session.log   every request the screens made, with status and duration
      logs\portal.log    every step of the collection inside נט המשפט
      updates\access.log every contact with the release server

    -Fresh moves the whole data directory aside first, so the run starts as a first
    install does. It **moves** rather than deletes: the archive holds real court documents,
    and a clean slate does not have to mean a destroyed one. The old directory is renamed
    beside the new one and named on screen.

.PARAMETER Fresh
    Start from an empty data directory. The existing one is renamed, never removed.

.PARAMETER ReportOnly
    Skip the launch and just print the report for whatever is already on disk.

.EXAMPLE
    .\scripts\record-session.ps1 -Fresh

.EXAMPLE
    .\scripts\record-session.ps1 -ReportOnly
#>
[CmdletBinding()]
param(
    [switch]$Fresh,
    [switch]$ReportOnly
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$exe = "$env:LOCALAPPDATA\Programs\Ahabal\AhabalHaMishpat.exe"
$root = "$env:LOCALAPPDATA\Ahabal"

if (-not (Test-Path -LiteralPath $exe)) {
    throw "לא נמצאה התקנה ב-$exe. הריצו קודם .\scripts\install-local.ps1"
}

if ($Fresh -and -not $ReportOnly) {
    # Closed first. A running instance holds the log files and the browser profile, and the
    # rename below would fail halfway with the data directory in two places at once.
    Get-Process AhabalHaMishpat -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 3

    if (Test-Path -LiteralPath $root) {
        $files = Get-ChildItem -LiteralPath $root -Recurse -File -Force -ErrorAction SilentlyContinue
        $name = "Ahabal-backup-$(Get-Date -Format 'yyyyMMdd-HHmmss')"

        # A rename of the top directory: one metadata operation on the same volume, so the
        # read-only archive documents inside are never touched. Copying them individually is
        # the known way to leave some behind — see docs/STATUS.md §6.
        Rename-Item -LiteralPath $root -NewName $name

        Write-Host "הנתונים הועברו הצידה (לא נמחקו):" -ForegroundColor Yellow
        Write-Host "  $env:LOCALAPPDATA\$name"
        Write-Host "  $($files.Count) קבצים · $([math]::Round(($files | Measure-Object Length -Sum).Sum/1MB,1)) MB"
        Write-Host ""
    }
}

if (-not $ReportOnly) {
    Write-Host "מפעיל עם הקלטה מלאה..." -ForegroundColor Cyan
    Write-Host "  הכרטיס יבקש קוד. אף אחד חוץ ממך אינו יכול להזין אותו." -ForegroundColor Yellow
    Write-Host ""

    $env:AHABAL_TRACE = '1'
    Start-Process -FilePath $exe

    Write-Host "כשתסיימו את האונבורדינג, הריצו:" -ForegroundColor Cyan
    Write-Host "  .\scripts\record-session.ps1 -ReportOnly"
    Write-Host ""
    return
}

# ---- the report ----------------------------------------------------------------------

Write-Host ""
& $exe --session-report "$env:TEMP\ahabal-session-report.txt"

Write-Host ""
Write-Host "הלוגים המלאים:" -ForegroundColor Cyan
foreach ($log in @(
    @{ What = 'בקשות הממשק'; Path = "$root\logs\session.log" },
    @{ What = 'האיסוף מנט המשפט'; Path = "$root\logs\portal.log" },
    @{ What = 'פניות לשרת העדכונים'; Path = "$root\updates\access.log" }
)) {
    if (Test-Path -LiteralPath $log.Path) {
        $lines = (Get-Content -LiteralPath $log.Path | Measure-Object -Line).Lines
        Write-Host ("  {0,-24} {1,6} שורות  {2}" -f $log.What, $lines, $log.Path)
    } else {
        Write-Host ("  {0,-24} {1}" -f $log.What, 'אינו קיים')
    }
}
