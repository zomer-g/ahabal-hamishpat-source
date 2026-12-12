# חתימת קוד (Authenticode)

למה חותמים ומה הבדיקה בעדכון: [`UPDATES.md`](UPDATES.md), "חתימת Authenticode". כאן — איך.

## 1. התעודה

**Certum Open Source Code Signing in the Cloud** (‏€49 לשנה, נרכשה בדצמבר 2026, פעילה מ‑12.12.2026
ועד 12.12.2027, ‏`CN=Open Source Developer Gai Zomer`; הגרסה החתומה הראשונה: 0.7.2). תעודה של
אדם פרטי, RSA 3072, מרשות שבתוכנית Trusted Root של מיקרוסופט — ולכן Smart App Control מאפשר
להריץ קובץ שחתום בה גם כשאין לו עדיין מוניטין. התנאי שלה: הפרויקט פתוח. קוד המקור מתפרסם ב‑
[`zomer-g/ahabal-hamishpat-source`](https://github.com/zomer-g/ahabal-hamishpat-source), עותק נקי
בלי היסטוריה (‏`docs/PRIVACY-SCAN-2026-12.md`).

המפתח הפרטי יושב בענן של Certum (‏SimplySign) ולא יוצא ממנו; כל חתימה דורשת קוד מאפליקציית
SimplySign בטלפון של גיא. זה עומד בכלל של `CLAUDE.md`: רק המחשב של גיא מפרסם גרסאות. **לא מעבירים
את הגישה ל‑SimplySign לסוד של GitHub Actions** — אותו נימוק כמו למפתח של קובץ הגרסה.

תוקף: עד 459 יום. חידוש = תעודה חדשה עם טביעת אצבע חדשה, **ואותו שם** — זה מה שההתקנות
המותקנות משוות (‏`AuthenticodeSigner`). מעבר לתעודה על שם אחר מחייב התקנה מחדש אצל כולם.

## 2. הכנה, פעם אחת למחשב

1. אימות הזהות מול Certum והפעלת התעודה — לפי המייל שלהם.
2. אפליקציית **SimplySign** בטלפון, ו‑**SimplySign Desktop** במחשב.
3. **Windows SDK** בשביל `signtool.exe` (‏`winget install Microsoft.WindowsSDK.10.0.26100`, או
   הרכיב "Windows SDK" ב‑Build Tools שכבר מותקנים לבניית רכיב העדכון).
4. מתחברים ב‑SimplySign Desktop (קוד מהטלפון). התעודה מופיעה במאגר של המשתמש:

```powershell
Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Format-List Subject, Thumbprint, NotAfter
setx AHABAL_CODESIGN_THUMBPRINT <Thumbprint>
```

## 3. בכל שחרור

SimplySign Desktop מחובר, ואז כרגיל:

```powershell
.\scripts\release.ps1 -Version <X.Y.Z>            # עם AHABAL_CODESIGN_THUMBPRINT
.\scripts\release.ps1 -Version <X.Y.Z> -Publish
```

הסקריפט חותם ומחתים בזמן (‏`http://time.certum.pl`) את `AhabalHaMishpat.exe` ו‑`AhabalUpdater.exe`
לפני האריזה; Inno חותם את תוכנת ההתקנה ואת `unins000.exe` שבתוכה; ובסוף הסקריפט מוודא שתוכנת
ההתקנה חתומה, ועוצר אם לא. חותמת הזמן היא מה שמשאיר את הקבצים תקפים גם אחרי שהתעודה פגה.

בדיקה ידנית של קובץ:

```powershell
Get-AuthenticodeSignature .\artifacts\ahabal-setup-<X.Y.Z>.exe | Format-List Status, SignerCertificate
```

## 4. הגרסה החתומה הראשונה

- התקנות קיימות (לא חתומות) מתעדכנות אליה כרגיל, דרך קובץ הגרסה החתום.
- **אבל:** על מחשב שבו Smart App Control כבר באכיפה, הגרסה הלא חתומה המותקנת לא נפתחת בכלל, ולכן
  גם לא תבדוק עדכון. שם צריך להוריד ולהריץ את תוכנת ההתקנה החדשה פעם אחת — דף ההורדה אומר את זה
  בטבלת "כשמשהו לא עובד".
- מכאן והלאה כל עדכון חייב להיות חתום באותו שם (‏`ElevatedUpdate`, קוד 8).
- לבדוק במחשב עם Smart App Control באכיפה: התקנה, הפעלה, עדכון, **והסרה**.

## 5. Azure Artifact Signing

ניסיון קודם (נובמבר 2026), חשבון `ahabalsigning` — אימות הזהות לעוסק פטור לא הסתיים. אהבל אינו
משתמש בו. אם האימות יאושר, החשבון יישמר לפרויקט שאינו בקוד פתוח (התעודה של Certum מחייבת קוד
פתוח); אם לא — למחוק אותו, כדי שהחיוב החודשי ייפסק.
