<#
.SYNOPSIS
    פותח את נט המשפט בחלון דפדפן אמיתי, ומקליט את הרשת בזמן שאתם מנווטים.

.DESCRIPTION
    עד היום כל יעד ניווט בתוכנה נגזר מתוך ה-HTML של הדף ואומת בניסיון. זה עבד, וזה עלה
    בכמה ריצות חיות וכמה הזנות PIN — כי הקוד של הדף אומר מה כפתור *עשוי* לעשות, ורק
    הבקשה אומרת מה הוא *עשה*.

    כאן ההיגיון הפוך: אתם נכנסים למסכים שאתם רוצים, וכל בקשה ותשובה נרשמות — שדות הטופס
    של כל postback, ה-JSON של כל קריאה, והסטטוס של הכול. האוטומציה נבנית מתוך התמליל.

    סגירת החלון מסיימת את ההקלטה.

.EXAMPLE
    .\scripts\portal-record.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

# Deliberately under TEMP and not the repo: Start-Process -ArgumentList joins its array
# without quoting, so a path containing a space (this repo lives under "CLAUDE CODE")
# splits into two arguments and the recording lands somewhere nobody thinks to look.
$outDir = Join-Path $env:TEMP 'ahabal-portal'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$out = Join-Path $outDir 'record.json'
$log = Join-Path $outDir 'record.log'
Remove-Item -LiteralPath $out, $log -Force -ErrorAction SilentlyContinue

$exe = Join-Path $env:LOCALAPPDATA 'Programs\Ahabal\AhabalHaMishpat.exe'
if (-not (Test-Path -LiteralPath $exe)) {
    throw "התוכנה אינה מותקנת. הריצו קודם: .\scripts\install-local.ps1"
}

Write-Host "נפתח חלון דפדפן על נט המשפט. תתבקשו להזין PIN פעם אחת." -ForegroundColor Cyan
Write-Host "היכנסו למסכים שאתם רוצים שהתוכנה תדע לקרוא — כתבי טענות, הגשות, מסמכים." -ForegroundColor Cyan
Write-Host "סגירת החלון מסיימת את ההקלטה.`n" -ForegroundColor Yellow

$proc = Start-Process -FilePath $exe -ArgumentList @('--portal-record', $out) -PassThru

$lastLogLength = 0
while (-not $proc.HasExited) {
    if (Test-Path -LiteralPath $log) {
        $content = Get-Content -LiteralPath $log -Encoding UTF8 -Raw
        if ($content -and $content.Length -gt $lastLogLength) {
            Write-Host $content.Substring($lastLogLength).TrimEnd()
            $lastLogLength = $content.Length
        }
    }
    Start-Sleep -Milliseconds 700
}

if (Test-Path -LiteralPath $out) {
    Write-Host "`nההקלטה נכתבה ל:" -ForegroundColor Green
    Write-Host "  $out"
} else {
    Write-Host "`nלא נוצרה הקלטה. הלוג: $log" -ForegroundColor Red
}
