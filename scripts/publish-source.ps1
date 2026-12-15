<#
.SYNOPSIS
    Bring the public source repository up to the code of a release: one clean commit, no history.

.DESCRIPTION
    The Certum Open Source certificate requires the code to be public, and it is published in
    zomer-g/ahabal-hamishpat-source. Not by pushing this repository: its history holds real case
    numbers, names and ID numbers that were cleaned from the tree but not from the past
    (docs/PRIVACY-SCAN-2026-12.md). The public repository gets one commit per release, of the
    tree only.

    What this does:
      1. Refuses unless the tracked tree is clean, so the snapshot is what was released.
      2. Clones the public repository into %TEMP%, replaces its tree with `git archive HEAD`
         (without the paths in $Excluded), and stages the difference.
      3. Scans every added line for what should never be public: Israeli ID numbers that pass the
         check digit, phone numbers, email addresses, case numbers, certificate thumbprints,
         personal paths and private hosts. A hit does not stop anything; it is printed, for a
         person to read.
      4. Commits as zomer-g with the GitHub noreply address, with no co-author line.
      5. Pushes only after the version number is typed back (ASCII on purpose: Windows
         PowerShell 5.1 reads Hebrew typed at Read-Host through the console code page). Run
         with -NoPush to stop before that.

    Nothing here touches the release itself. A failure leaves the installers and the update
    channel as they were.

.PARAMETER Version
    The released version, for the commit message and to check that HEAD is that version.

.PARAMETER NoPush
    Build, scan and commit in %TEMP%, print what would be pushed, and stop.

.EXAMPLE
    .\scripts\publish-source.ps1 -Version 0.7.3
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$SourceRepo = 'zomer-g/ahabal-hamishpat-source',
    [switch]$NoPush
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

# Paths in this repository that the public one must not have.
#   release.yml runs on every v* tag with contents: write, builds an UNSIGNED exe and attaches it
#   to the release — in a public fork of the tree it would put unsigned files beside signed ones.
$Excluded = @('.github/workflows/release.yml')

# Values the scan reports but that are synthetic or public on purpose.
$Allowed = @(
    '111111118', '052-0000000', '077-0000000',
    '30901226+zomer-g@users.noreply.github.com', 'noreply@github.com'
)

function Invoke-Git {
    & git @args
    if ($LASTEXITCODE -ne 0) { throw "git $($args -join ' ') נכשל." }
}

# --- 1. The tree is what was released ---------------------------------------------------

$dirty = & git status --porcelain --untracked-files=no
if ($dirty) {
    throw "יש שינויים שלא נשמרו בקבצים שבמעקב. שמרו אותם בקומיט (או בטלו) והריצו שוב — העותק הציבורי נבנה מ-HEAD."
}

$props = & git show HEAD:Directory.Build.props
$headVersion = [regex]::Match(($props -join "`n"), '<Version>([^<]+)</Version>').Groups[1].Value
if ($headVersion -ne $Version) {
    throw "ב-HEAD הגרסה היא $headVersion, לא $Version. עברו לקומיט של הגרסה שפורסמה."
}

$headSha = (& git rev-parse --short HEAD).Trim()

$changelog = Get-Content -LiteralPath (Join-Path $repoRoot 'web\src\changelog\changelog.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$entry = @($changelog.releases) | Where-Object { $_.version -eq $Version } | Select-Object -First 1
$summary = if ($entry) { [string]$entry.summary } else { '' }

# --- 2. The snapshot ---------------------------------------------------------------------

$work = Join-Path $env:TEMP "ahabal-source-$Version"
if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
New-Item -ItemType Directory -Path $work | Out-Null
$clone = Join-Path $work 'repo'
$tarPath = Join-Path $work 'tree.tar'

Write-Host "מושך את $SourceRepo..." -ForegroundColor Cyan
Invoke-Git clone --quiet "https://github.com/$SourceRepo.git" $clone

Invoke-Git archive --format=tar -o $tarPath HEAD

Get-ChildItem -LiteralPath $clone -Force | Where-Object Name -ne '.git' | Remove-Item -Recurse -Force
& "$env:SystemRoot\System32\tar.exe" -xf $tarPath -C $clone
if ($LASTEXITCODE -ne 0) { throw "פריסת העץ נכשלה." }

foreach ($path in $Excluded) {
    $full = Join-Path $clone $path
    if (Test-Path -LiteralPath $full) { Remove-Item -LiteralPath $full -Recurse -Force }
}

Push-Location $clone
try {
    Invoke-Git add -A
    $changed = @(& git diff --cached --name-status)
    if ($changed.Count -eq 0) {
        Write-Host "העותק הציבורי כבר זהה לקוד של $Version. אין מה לדחוף." -ForegroundColor Green
        Pop-Location
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
        Push-Location $repoRoot
        return
    }

    # --- 3. Privacy scan of what is added ------------------------------------------------

    $added = @(& git diff --cached -U0 --no-color | Where-Object { $_ -match '^\+' -and $_ -notmatch '^\+\+\+ ' })
    $text = $added -join "`n"

    $patterns = [ordered]@{
        'כתובת מייל'         = '[\w.+-]+@[\w-]+\.[\w.]+'
        'טלפון'              = '\b0(?:5\d|7\d|[2-489])-?\d{7}\b'
        'מספר תיק'           = '\b(?!(?:19|20)\d\d-)\d{3,5}-(?:0[1-9]|1[0-2])-\d{2}\b'
        'טביעת אצבע (40 hex)' = '\b[0-9A-Fa-f]{40}\b'
        'נתיב אישי'          = '(?i)\b[A-Z]:\\Users\\(?!<|demo\b|Public\b)[^\\\s"''`]+'
        'שרת פרטי'           = '(?i)\b[\w-]+\.(?:workers\.dev|pages\.dev|onrender\.com)\b'
        'מספר רישיון'        = 'מ\.ר\.?\s*\d{4,}'
        'סוד'                = '(?i)(?:password|secret|token|api[_-]?key)\s*[:=]\s*["''][^"'']{8,}'
    }

    $hits = New-Object System.Collections.Generic.List[string]
    foreach ($name in $patterns.Keys) {
        foreach ($m in [regex]::Matches($text, $patterns[$name])) {
            if ($Allowed -notcontains $m.Value) { $hits.Add("$name`t$($m.Value)") }
        }
    }

    # An Israeli ID: eight or nine digits that pass the check digit.
    foreach ($m in [regex]::Matches($text, '(?<![\d.])\d{8,9}(?![\d.])')) {
        $digits = $m.Value.PadLeft(9, '0')
        $sum = 0
        for ($i = 0; $i -lt 9; $i++) {
            $d = [int]::Parse($digits[$i]) * (1 + $i % 2)
            if ($d -gt 9) { $d -= 9 }
            $sum += $d
        }
        if ($sum % 10 -eq 0 -and $Allowed -notcontains $m.Value) { $hits.Add("ת`"ז (ספרת ביקורת תקינה)`t$($m.Value)") }
    }

    $hits = @($hits | Sort-Object -Unique)

    # --- 4. Commit -------------------------------------------------------------------------

    $message = "אהבל המשפט $Version — קוד המקור"
    $msgPath = Join-Path $work 'message.txt'
    $body = if ($summary) { "$message`n`n$summary`n" } else { "$message`n" }
    [IO.File]::WriteAllText($msgPath, $body, (New-Object Text.UTF8Encoding $false))

    Invoke-Git -c user.name=zomer-g -c user.email=30901226+zomer-g@users.noreply.github.com commit --quiet -F $msgPath

    Write-Host ""
    Write-Host "העותק הציבורי של $Version (מ-$headSha), $($changed.Count) קבצים שהשתנו:" -ForegroundColor Cyan
    $changed | ForEach-Object { Write-Host "  $_" }
    Write-Host ""

    if ($hits.Count -gt 0) {
        Write-Host "הסריקה מצאה ערכים שצריך לקרוא לפני שהם פומביים:" -ForegroundColor Yellow
        $hits | ForEach-Object { Write-Host "  $_" -ForegroundColor Yellow }
        Write-Host "  (כדי לראות איפה: git -C `"$clone`" show HEAD)" -ForegroundColor Yellow
    }
    else {
        Write-Host "הסריקה לא מצאה ת`"ז, טלפון, מייל, מספר תיק, טביעת אצבע, נתיב אישי או סוד בשורות שנוספו." -ForegroundColor Green
    }

    # --- 5. Push, only on a person's word -------------------------------------------------

    if ($NoPush) {
        Write-Host ""
        Write-Host "לא נדחף (-NoPush). הקומיט מחכה ב-$clone." -ForegroundColor Yellow
        return
    }

    Write-Host ""
    $answer = Read-Host "לדחוף ל-$SourceRepo? מה שנדחף שם פומבי. הקלידו $Version כדי לדחוף"
    if ($answer.Trim() -ne $Version) {
        Write-Host "לא נדחף. הקומיט מחכה ב-$clone; אפשר להריץ שוב מאוחר יותר." -ForegroundColor Yellow
        return
    }

    Invoke-Git push --quiet origin HEAD:main

    $local = (& git rev-parse HEAD).Trim()
    $remote = ((& git ls-remote origin refs/heads/main) -split '\s+')[0]
    if ($remote -ne $local) { throw "הדחיפה דווחה כמוצלחת, אבל main ב-$SourceRepo אינו הקומיט שנדחף." }

    Write-Host "קוד המקור של $Version פורסם ב-https://github.com/$SourceRepo" -ForegroundColor Green
}
finally {
    Pop-Location
}

Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
