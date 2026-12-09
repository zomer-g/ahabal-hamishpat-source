# שחרור 0.7.0 — משימות לסשן מקומי על המחשב של גיא

> **פרומפט לסשן Claude Code מקומי**, על המחשב של גיא בלבד. רק שם יושב מפתח החתימה, ורק שם
> מותר לפרסם (‏CLAUDE.md, "שחרור גרסה"). הסשן בענן הכין את הגרסה בענף
> `claude/affectionate-feynman-ymspld`. הסשן הזה מוודא שהיא עובדת על ווינדוס, ומביא אותה
> לפרסום. **הוא מפרסם רק אחרי שגיא אישר במפורש.**

## הקשר — קרא לפני שמתחילים

- `docs/SECURITY-AUDIT.md`: הממצאים, ובמיוחד "מצב התיקון — 0.7.0" ו"מה נשאר לאמת על ווינדוס".
- `docs/UPDATES.md`, הסעיפים "מפתח מוצפן, ומפתח גיבוי", "התקנה ב‑Program Files", "תפוגה, מוצר וערוץ".
- `docs/STATUS.md` §0.18 ו‑§7.
- `git log main..claude/affectionate-feynman-ymspld`: שישה קומיטים, כל אחד מסביר את עצמו.

מה **לא** נבדק בענן, ולכן הוא עיקר העבודה כאן:

1. **סקריפטי ה‑PowerShell** (`release.ps1`, `new-release-key.ps1`, `build-installer.ps1`). נערכו בלי
   PowerShell זמין, ולא עברו אפילו פרסינג.
2. **בניית `AhabalUpdater.exe` ב‑NativeAOT ל‑win-x64.** נבדק רק קומפילציית AOT ללינוקס.
3. **התנהגות WebView2 בפועל:** מדיניות הניווט, המציג, ההורדות.
4. **הבדיקות על ווינדוס.** בלינוקס נכשלו שלוש — ‏`AppLocationTests` ×2 ו‑`NotificationStoreTests.Is_not_readable_as_plain_text_on_disk` —
   בגלל נתיבי ווינדוס ו‑DPAPI. על ווינדוס כולן צריכות לעבור.

## כללים לסשן הזה — אין חריגים

- **סיסמת מפתח החתימה לעולם אינה עוברת דרכך.** לא כארגומנט, לא במשתנה סביבה, לא בקובץ ולא
  בצ'אט. כל פקודה ששואלת סיסמה — `new-release-key.ps1 -Encrypt`, ‏`-Backup`, ‏`release.ps1` —
  **גיא מריץ בעצמו בטרמינל**, בחלון PowerShell משלו או עם קידומת `!` בסשן. אתה מכין, מסביר
  ובודק את התוצאה.
- **לא קוראים את קובץ המפתח הפרטי** (`%USERPROFILE%\.ahabal\*.pem`) ולא מעתיקים אותו. מותר לבדוק
  רק את שורת הכותרת: `Select-String -Path <קובץ> -Pattern 'BEGIN ENCRYPTED PRIVATE KEY' -Quiet`.
- **`-Publish` רק אחרי "כן" מפורש מגיא, לאותה פקודה, באותו רגע.** אישור לשלב קודם אינו אישור לפרסום.
- **בדיקה שנכשלת מתקנים, לא מדלגים עליה.** תיקון קוד נעשה בקומיט נפרד, עם בדיקה שמוכיחה אותו.
- **PIN לעולם אינו אוטומטי.** בבדיקות החיות גיא מקליד את הקוד.

## המשימות, לפי הסדר

### 1. סביבה

1. `git fetch` ומעבר לענף `claude/affectionate-feynman-ymspld`. **שאל את גיא** אם לשחרר מהענף,
   או קודם למזג ל‑`main`. ברירת המחדל המומלצת: PR, מיזוג, ושחרור מ‑`main`.
2. **סגור את התוכנה** לפני כל בנייה או התקנה (CLAUDE.md).
3. בדוק שמותקן רכיב **"Desktop development with C++"**, שדרוש ל‑NativeAOT. בדיקה:
   `& "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`.
   אם הפלט ריק, הצע לגיא את ההתקנה:
   `winget install Microsoft.VisualStudio.2022.BuildTools --override "--wait --passive --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"`.
   ההתקנה דורשת אישור מנהל, ולכן גיא מאשר.
4. Inno Setup 6 ו‑`gh` מחוברים, כמו בכל שחרור.

### 2. הסקריפטים עוברים פרסינג

לכל `.ps1` ב‑`scripts\`, ב‑Windows PowerShell 5.1 (‏`powershell.exe`, לא `pwsh`):

```powershell
$errors = $null
[System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path $f), [ref]$null, [ref]$errors) | Out-Null
$errors
```

בדוק גם שכל קובץ עדיין מתחיל ב‑BOM של UTF-8 (‏`EF BB BF`). בלעדיו PowerShell 5.1 שובר את העברית.
תקן כל שגיאה, וקומט.

### 3. בנייה ובדיקות

```powershell
dotnet test Ahabal.slnx
npm ci --prefix web; npm run build --prefix web; npm run test --prefix web; npm run lint:contrast --prefix web
dotnet publish src\Ahabal.Updater\Ahabal.Updater.csproj -c Release -r win-x64 -o artifacts\updater-check
```

- הכל עובר, כולל שלוש הבדיקות שנכשלו בלינוקס.
- ב‑`artifacts\updater-check` נוצר `AhabalUpdater.exe` של כמה מגה. הרצה בלי ארגומנטים יוצאת
  בקוד 2. מחק את התיקייה אחרי הבדיקה.

### 4. המפתח — גיא מריץ, אתה מלווה

1. **הצפנת המפתח הקיים:** גיא מריץ `.\scripts\new-release-key.ps1 -Encrypt`. אחר כך ודא שהקובץ
   מתחיל ב‑`BEGIN ENCRYPTED PRIVATE KEY`, ושטביעת האצבע שהודפסה היא **`3957334065db7063`**. אם
   היא שונה — עצור. משהו אינו כפי שהוא נראה.
2. **מפתח גיבוי:** גיא מחבר כונן USB ומריץ
   `.\scripts\new-release-key.ps1 -Backup -Path <כונן>:\ahabal-backup-signing-key.pem`.
   הסקריפט מדפיס שורה אחת. הוסף אותה ל‑`TrustedPublicKeys` ב‑`src\Ahabal.Core\Updates\ReleaseKeys.cs`,
   במקום שההערה שם מסמנת, עם הערה שבה טביעת האצבע והתאריך. קומט: "Trust the offline backup
   signing key". אחר כך גיא מוציא את הכונן ושומר אותו במקום אחר מהמחשב.
3. הרץ שוב `dotnet test Ahabal.slnx`.

### 5. בנייה בלי פרסום — גיא מריץ

`.\scripts\release.ps1 -Version 0.7.0`. הסקריפט ישאל את הסיסמה. ודא:

- ב‑`artifacts\` יש `ahabal-setup-0.7.0.exe`, ‏`ahabal-0.7.0-win-x64.zip`, ‏`manifest.json`, ‏`manifest.json.sig`.
- ב‑ZIP יש גם `AhabalHaMishpat.exe` וגם `AhabalUpdater.exe`, ו‑`wwwroot\index.html`.
- ב‑`manifest.json` יש `product: "ahabal"`, ‏`channel: "stable"`, ו‑`expiresAt` כ‑180 יום קדימה.
- הופיעה אזהרה שאין חתימת Authenticode. זה צפוי.

### 6. בדיקה חיה — עם גיא, על המחשב שלו

התקן את `ahabal-setup-0.7.0.exe`, התקנה מהירה ל‑Program Files, ופתח. גיא מקליד את הקוד בכל
בקשה. לכל סעיף רשום מה נראה בפועל, לא מה היה אמור להיראות:

1. **סנכרון מלא בכרטיס:** כל התיקים, כולל שם התיק, דיונים וכתבי טענות מהאתר, ופתיחת מסמך
   מהפורטל. אחר כך עבור על `%LOCALAPPDATA%\Ahabal\logs\portal.log` וחפש:
   - **"נחסם"**: ניווט אל מארח שמדיניות הניווט חסמה. אם יש שורה כזו על מארח של בית המשפט או
     על מארח שהפורטל צריך באמת, זה באג ב‑`NavigationPolicy`. תקן, עם בדיקה.
   - **"ביקש את תעודת הכרטיס — הבקשה סורבה"**: אותו דבר.
   - **"הורדה שלא התבקשה"**: אותו דבר.
2. **המציג:** פתח מסמך PDF, נספח שהוא תמונה, ואם יש, קובץ טקסט. כולם מוצגים בתוך התוכנה. אם יש
   בתיק קובץ HTML או DOCX, הוא יורד ואינו מוצג. אם מסמך PDF לא מוצג, זו רגרסיה. בדוק את
   `Content-Security-Policy` ב‑`DocumentServing`.
3. **מעקב ציבורי:** בדוק תיק אחד במעקב. הבאנר מופיע ושורה נרשמת ב‑`public\access.log`.
4. **מצב הדגמה:** קיצור הדרך "הדגמה" נפתח ועובד.
5. **ה‑API המקומי**, אם מופעל אצל גיא: ‏CRM עדיין קורא תיקים ומסמכים.
6. **מסלול העדכון החדש** — בדיקה בלי פרסום:
   - בנה גרסת ניסיון 0.7.1 לתיקייה נפרדת: ‏`-OutputDirectory`, ו**בלי** `-Publish`.
   - הפנה אליה את `UpdateFeedUrl` בהגדרות, דרך שרת סטטי מקומי ב‑https. אם זה מסובך מדי, **דלג
     וכתוב שדילגת**. אל תפרסם 0.7.1 לריפו השחרורים כדי לבדוק.
   - אם רץ: חלון האישור מציג את `AhabalUpdater.exe`, העדכון מותקן, ו‑`AhabalUpdater.exe.old`
     נשאר עד אתחול.
   - החזר את `UpdateFeedUrl` לברירת המחדל.

אם משהו נכשל, תקן, הוסף בדיקה, בנה שוב (סעיף 5), ובדוק שוב את מה שנפגע.

### 7. פרסום — רק אחרי אישור מפורש

1. סכם לגיא מה עבר, מה נכשל ותוקן, ועל מה דילגת.
2. ודא שרשומת 0.7.0 ב‑`changelog.json` ו‑`docs\RELEASES-README.md` עדיין נכונות אחרי התיקונים.
3. אם נוספו תיקונים אחרי הבנייה האחרונה, בנה שוב.
4. שאל: **"לפרסם את 0.7.0 עכשיו?"** רק על "כן" מפורש, גיא מריץ:
   `.\scripts\release.ps1 -Version 0.7.0 -Publish`
5. אחרי הפרסום:
   - ודא שהשחרור קיים ב‑`zomer-g/ahabal-releases`, ושדף ההורדה זהה ל‑`docs\RELEASES-README.md`.
     הסקריפט בודק זאת, אבל תסתכל בעצמך.
   - עדכן ב‑`docs\STATUS.md` §0.18 ש‑0.7.0 שוחררה ומה נבדק חי, ועדכן את טבלת המצב
     ב‑`docs\SECURITY-AUDIT.md`. קומט ודחוף.
   - הזכר לגיא: המניפסט פג אחרי 180 יום. לפני כן — גרסה חדשה, או
     `.\scripts\release.ps1 -Version 0.7.0 -Resign -Publish`. הצע ליצור תזכורת.

### 8. לא בסשן הזה

- **שלב 3 של התוכנית** (S12–S14, ‏S18, ‏S19, ‏S21, ושארית S17): גרסה נפרדת, אחרי ש‑0.7.0 בשטח.
- **Authenticode:** רק כשתהיה תעודת חתימת קוד. אז `-CodeSigningThumbprint`, והצעד שמתואר
  ב‑`docs\UPDATES.md`.
