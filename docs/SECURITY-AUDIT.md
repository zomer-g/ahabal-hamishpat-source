# בדיקת אבטחה ותוכנית תיקון — 7.11.2026

בדיקה סטטית של כל הריפו: השרת המקומי, שלושת דפדפני ה‑WebView2, ערוץ העדכונים ותוכנת
ההתקנה, האחסון, ה‑SPA, ה‑CI והתלויות. **שום דבר לא הורץ על ווינדוס** — כל ממצא שתלוי
בהתנהגות ווינדוס (תווים אסורים בשמות, UAC, מארח ה‑single-file) מאומת מקריאת הקוד בלבד,
ומסומן כך. ממצאי החומרה הגבוהה נבדקו פעמיים, בנפרד, מול הקוד.

## מצב התיקון — 0.7.0

שלבים 1 ו‑2 מומשו בגרסה 0.7.0, ששוחררה ב‑7.11.2026. שלב 3 עדיין פתוח.

| ממצא | מצב | איפה |
|---|---|---|
| S1 | **תוקן** | `Ahabal.Server/DocumentServing.cs` (רשימת היתר inline, `CSP: sandbox`, ‏`nosniff`, ‏`no-referrer`, ‏CSP של האפליקציה ככותרת) · ‏`LoopbackGuard` דוחה `Sec-Fetch-Site` זר · ‏Production קבוע |
| S3, S4 | **תוקן** | `Ahabal.Core/Storage/SafePath.cs` — דוחה ולא מנקה · ‏`PathRefusal` מחזיר 400 · ‏PUT של טיוטה שומר את רשימת הקבצים של השרת |
| S5, S6, S15, S16 | **תוקן** | `Ahabal.Core/Portal/NavigationPolicy.cs` · ‏`WebView2PortalBrowser` · ‏`MainWindow` · ‏`SchannelSoapTransport` (בלי הפניות, תעודה רק למארח השירות) · ‏`ResponseUnwrapper` בלי DTD |
| S11 | **תוקן** | ת"ז סינתטיות · כלל ב‑`.gitleaks.toml` · ‏`IdNumberHygieneTests`. נמצאה ת"ז שנייה, של עורכת דין אחרת, והוחלפה יחד עם שמה, וגם טביעת אצבע מלאה של תעודה. ההיסטוריה לא שוכתבה, לפי ההחלטה |
| S2 | **תוקן** | `Ahabal.Updater/` — ‏`AhabalUpdater.exe` ב‑NativeAOT · ‏`StartupHookSupport=false` בתוכנה |
| S7 | **תוקן** | `expiresAt`/`product`/`channel` חתומים · תפוגה וגרסה ישנה הם "נכשל" · ‏`release.ps1 -Resign` |
| S8 | **מוכן, כבוי** | `release.ps1 -CodeSigningThumbprint` · Inno חותם את תוכנת ההתקנה וההסרה · `ElevatedUpdate` דורש אותו חותם · תעודת Certum בהנפקה (‏`docs/CODE-SIGNING.md`) |
| S9 | **תוקן** | המפתח הראשי מוצפן (`3957334065db7063`) · מפתח גיבוי `337a53aa130ec42e` ב‑`ReleaseKeys.cs`, מוצפן ושמור מחוץ למחשב, במנהל סיסמאות |
| S10 | **תוקן** | `AppPaths.UpdatesDirectory` תמיד בפרופיל |
| S17 | **תוקן ברובו** | קריאת מניפסט חסומה תוך כדי זרימה · גבולות לפריסה · אין ADS. נשארו: גבול גוף בקשה כללי, ‏`PngPdfWriter` |
| S20 | **תוקן** | פעולות מוצמדות ל‑SHA · ‏Dependabot |
| S19 | **תוקן** (12.2026) | `LoopbackGuard` — כשל סגור לפני שהכתובת ידועה, כל טוקן רק בפורט שלו. ‏[`SECURITY-REVIEW-2026-12.md`](SECURITY-REVIEW-2026-12.md) R1 |
| S12 | **תוקן ברובו** (12.2026) | `ProtectedStore` שומר קובץ שלא נקרא ו‑`Flush(true)`. נשאר: באנר |
| S14 | **תוקן ברובו** (12.2026) | ת"ז ממוסכת במצבי האבחון, מנפיק במקום נושא. נשאר: המקליט |
| S21 | **חלקית** (12.2026) | הערת ה‑entropy, שורת "נתונים ולא הוראות" בסקיל. נשארו: autofill, ‏`ASFW_ANY`, ‏`IsReadOnlyName` |
| S13, S18 (חלקית) | פתוח | שלב 3 |

**סטייה מהתוכנית:** לא נוסף `sandbox` ל‑iframes של המציג. ‏Chromium אינו מריץ את מציג ה‑PDF
במסגרת sandbox, וזה היה מעלים כל מסמך. ההגנה נשענת על השרת: כל מה שאינו PDF מוגש עם
`CSP: sandbox`, שחל על המסמך עצמו בלי קשר למסגרת. ‏PDF מוצג במציג של הדפדפן, במקור משלו.

### מה אומת על ווינדוס, לפני השחרור (7.11.2026)

| סעיף | מצב |
|---|---|
| 1. רכיב העדכון | **נבנה ונבדק חלקית.** ‏NativeAOT נבנה; יוצא בקוד 2 בלי ארגומנטים ועם דגל זר; החבילה נפרסת בקוד העדכון. עדכון 0.7.0→0.7.1 דרכו **לא נבדק** — ייבדק בעדכון האמיתי הבא |
| 2. המציג | גיא בדק בעין; אין בדיקה מתועדת לכל סוג |
| 3. סנכרון חי | **עבר.** 58 תיקים, פרטי התיק מהאתר. ב‑`portal.log` אין ניווט חסום, בקשת תעודה שסורבה או הורדה שלא התבקשה |
| 4. מעקב ציבורי | **לא נבדק** |
| 5. הסקריפטים | **עברו**, אחרי שני תיקונים ב‑`release.ps1` (‏`vswhere` ב‑PATH; מחיקה שנכשלת בשקט) |

נמצא בבדיקה החיה ותוקן לפני השחרור: כשל בבדיקת העדכון הסתיר את כפתור הקוד. ‏`STATUS.md` §0.18.

הרשימה המקורית, כפי שנכתבה לפני הבדיקה:

הבדיקות רצו כאן על לינוקס (‏788 עוברות; 3 נכשלות גם לפני השינוי, בגלל נתיבי ווינדוס ו‑DPAPI).
מה שתלוי בווינדוס עצמו לא נבדק:

1. **רכיב העדכון:** ‏`release.ps1` בונה אותו (דורש "Desktop development with C++"). עדכון מ‑0.6.6
   ל‑0.7.0 ב‑Program Files עובר בדרך הישנה. אחר כך, עדכון מ‑0.7.0 לגרסת ניסיון 0.7.1 צריך להציג
   בחלון האישור את `AhabalUpdater.exe`, ולהשאיר `.old` שנמחק באתחול.
2. **המציג:** ‏PDF, תמונה וטקסט מוצגים. ‏HTML יורד ולא מוצג.
3. **סנכרון חי עם כרטיס:** כל התיקים, כולל הורדת מסמכים מהפורטל. מדיניות הניווט חוסמת כל
   כתובת שאינה https על `court.gov.il`; אם הפורטל עובר במקום כלשהו דרך מארח אחר, זה יופיע
   ב‑`portal.log` כ"ניווט אל … נחסם".
4. **מעקב ציבורי:** בדיקה של תיק אחד.
5. **הסקריפטים:** ‏`new-release-key.ps1 -Encrypt`, ‏`-Backup`, ו‑`release.ps1` בלי `-Publish`. ‏PowerShell
   לא היה זמין בסביבה שבה נכתבו.

## מודל האיום

| תוקף | מה יש בידיו | למה זה ריאלי כאן |
|---|---|---|
| **מסמך עוין** | קובץ שצד שכנגד הגיש לתיק, נמסר דרך נט המשפט | עורך הדין פותח מסמכים של הצד השני כל יום. זה הערוץ החשוב ביותר |
| **דף עוין בדפדפן הרגיל** | JavaScript ב‑Chrome/Edge של עורך הדין | מגיע לכל פורט ב‑127.0.0.1 |
| **תהליך מקומי באותו משתמש** | קוד שרץ כמשתמש (תוסף, חבילת npm, תוכנה זדונית) | מחוץ לגבול ברוב המקרים, למעט העלאת הרשאות |
| **משתמש מקומי אחר** | חשבון אחר באותו מחשב | רלוונטי כשהארכיון הועבר לכונן אחר |
| **ריפו השחרורים / הרשת** | שליטה ב‑GitHub או בתעבורה | מוגן בחתימה — בדקנו מה בדיוק היא מכסה |
| **שרת שאינו בית המשפט** | שרת TLS שמבקש תעודת לקוח | הכרטיס החכם הוא זהות משפטית |

## תמונת מצב

היסודות טובים: האזנה רק ל‑loopback, טוקן אקראי שמוזרק בקוד נייטיב ולא נחשף ל‑JavaScript,
בדיקת Host ו‑Origin נגד DNS rebinding, CSP קפדני ב‑SPA, חתימת מניפסט נכונה (ECDSA P‑256
על הבייטים הגולמיים, לפני פענוח), ערוץ עדכונים שנכשל סגור, פרופילי WebView2 נפרדים, ודפדפן
ציבורי שמסרב לתעודה בלי להסתכל. אין `BinaryFormatter`, אין `TypeNameHandling`, אין
`dangerouslySetInnerHTML`, אין `ServerCertificateCustomValidationCallback`.

הבעיה המרכזית היא **שרשרת אחת**: מסמך HTML מתיק נפתח בתוך מקור האפליקציה, עם הטוקן.
משם, כל ממצא "בינוני" שדורש טוקן הופך לחמור.

## הממצאים

| מזהה | חומרה | כותרת | אומת |
|---|---|---|---|
| **S1** | **גבוהה** | מסמך HTML מתיק רץ כסקריפט במקור האפליקציה ומקבל את הטוקן | קוד, מקצה לקצה |
| **S2** | **גבוהה** | העדכון המוגבה רץ מקובץ single-file שחלק מהטעינה שלו בשליטת המשתמש | קוד; התנהגות ריצה לא נבדקה |
| **S3** | בינונית (גבוהה עם S1) | מחיקת ארכיון תיק בלי הכלה — `..:` מוחק את תיקיית הנתונים | קוד; תלוי בווינדוס |
| **S4** | בינונית (גבוהה עם S1) | אריזת הגשה כותבת לנתיב שהלקוח בחר — עד תיקיית Startup | קוד |
| **S5** | בינונית | דפדפן הכרטיס מגיש את התעודה לכל שרת שמבקש, ואין לו רשימת היתר לניווט | קוד |
| **S6** | בינונית | WebView הראשי — אין רשימת היתר לניווט, והטוקן מוזרק לכל בקשה אל הבסיס | קוד |
| **S7** | בינונית | מניפסט חתום ישן מוצג כ"מעודכן", ואין לו תוקף | קוד |
| **S8** | בינונית | אין חתימת Authenticode — לא לתוכנה ולא לתוכנת ההתקנה | קוד |
| **S9** | בינונית | מפתח החתימה הוא PEM לא מוצפן על מחשב פיתוח | קוד |
| **S10** | בינונית | תיקיית העדכונים זזה עם הארכיון, והקובץ המוכן מורץ בלי בדיקת hash חוזרת | קוד; תלוי ב‑ACL |
| **S11** | בינונית | ת"ז אמיתית ושם מלא של בעל הריפו בקוד ובבדיקות | קוד, היסטוריית git |
| **S12** | נמוכה | קריאה שנכשלה (DPAPI/JSON) נחשבת ריקה ונכתבת מעל נתונים טובים | קוד |
| **S13** | נמוכה | תיקיית נתונים מותאמת בלי ACL, וכולל UNC | קוד |
| **S14** | נמוכה | ת"ז ונושאי תעודות ביומנים ובהקלטות אבחון | קוד |
| **S15** | נמוכה | הורדות לא צפויות בדפדפנים הנסתרים | קוד |
| **S16** | נמוכה | SOAP: עוקב אחרי הפניות עם התעודה, ו‑`XmlDocument` בלי איסור DTD | קוד |
| **S17** | נמוכה | מגבלות גודל רק אחרי הורדה מלאה, וגוף בקשה של 200MB בכל נקודת קצה | קוד |
| **S18** | נמוכה | חשיפת פרטי שגיאה, ואפשרות לדף שגיאות מפתחים | קוד |
| **S19** | נמוכה | שני הטוקנים תקפים בשני הפורטים; בדיקת Host מדולגת לפני אתחול ואינה נבדקת | קוד |
| **S20** | נמוכה | CI: פעולות צד שלישי בתגית צפה, עם `contents: write` | קוד |
| **S21** | מידע | שונות — ראו בסוף | — |

---

### S1 — מסמך HTML מתיק רץ כסקריפט במקור האפליקציה (גבוהה)

**איפה:**
- `ApiEndpoints.cs:1853` ו‑`LocalQueryApi.cs:470` — `ContentTypeFor` ממפה `html`/`htm` ל‑`text/html`.
- `/api/documents/{id}/content` ו‑`/api/cases/{k}/documents/{id}/attachments/{n}/content` מגישים
  inline מ‑127.0.0.1.
- ה‑iframe בצפייה בלי `sandbox`: `web/src/pages/DocumentPage.tsx:141`, `AttachmentPage.tsx:68`,
  `PortalDocumentPage.tsx:283`, `WatchedDocumentPage.tsx:265`.
- `MainWindow.xaml.cs:501-505` מזריק `X-Ahabal-Token` לכל בקשה אל הבסיס, בכל הקשר — כולל
  בקשות שה‑iframe עצמו שולח.
- ה‑CSP קיים רק כ‑`<meta>` ב‑`web/index.html`. הוא אינו חל על המסמך שבתוך המסגרת, והשרת
  אינו שולח שום כותרת אבטחה (`Content-Security-Policy`, `X-Content-Type-Options`).
- הסיומת מגיעה ממעטפת המסמך (`DocumentStreamReader.cs:305`). `BuildFileName` מקבל כל סיומת
  אלפאנומרית עד 8 תווים (`CaseArchive.cs:688`).

**התרחיש:** הצד שכנגד מגיש נספח בסיומת `.html`. עורך הדין פותח אותו בתוכנה. הסקריפט שבו
רץ באותו מקור כמו ה‑SPA. כל `fetch('/api/…')` שלו מקבל את הטוקן מהקוד הנייטיב ועובר את
`LoopbackGuard`, כי ה‑Host, ה‑Origin והטוקן כולם תקינים. מכאן הוא יכול:
- לקרוא את כל התיקים, המסמכים וההגדרות (כולל ת"ז עורך הדין ו‑`LocalApiToken`), ולשלוח
  הכל החוצה, כי אין עליו CSP;
- להנפיק מפתח אינטגרציה ולהפעיל את ה‑API המקומי;
- להפנות את תיקיית הנתונים לשיתוף רשת (`PUT /api/setup/data-location`);
- להקפיץ בקשת PIN (`POST /api/card/unlock`);
- לשרשר ל‑S3 (מחיקת הארכיון) ול‑S4 (כתיבה ל‑Startup — הרצת קוד).

**לא אומת:** האם נט המשפט מקבל או מחזיר קבצי HTML. גם אם לא היום, ההגנה לא יכולה להישען
על כך.

### S2 — העדכון המוגבה נטען ממקורות שבשליטת המשתמש (גבוהה)

**איפה:** `ElevatedUpdate.cs:141-155` (‏`runas` על הקובץ שב‑Program Files);
`Ahabal.Shell.csproj:21`, `release.ps1:170`, `build-installer.ps1:66`, `install-local.ps1:52` —
`IncludeNativeLibrariesForSelfExtract=true`. אין `StartupHookSupport=false`.

התכנון מתייחס ל‑UAC כגבול: מעלים רק את הקובץ שב‑Program Files ובודקים הכל מחדש. אבל זה
קובץ single-file שמחלץ את ה‑DLL‑ים הנייטיביים (WPF, ‏`WebView2Loader.dll`) ל‑`%TEMP%\.net\…`
של המשתמש. בנוסף, משתני סביבה מ‑`HKCU\Environment` — ‏`DOTNET_STARTUP_HOOKS`,
`CORECLR_ENABLE_PROFILING`/`CORECLR_PROFILER_PATH`, ‏`DOTNET_ADDITIONAL_DEPS` — עוברים לתהליך
המוגבה בהסכמה. Startup hook רץ לפני `Main`, ולכן שום בדיקה ב‑`Run` לא תעצור אותו.

**התרחיש:** תוכנה זדונית שרצה כמשתמש שותלת DLL בתיקיית החילוץ, או קובעת משתנה סביבה,
ומחכה לעדכון הבא. עורך הדין מאשר את חלון ה‑UAC של "אהבל", והקוד רץ כמנהל.

**הסתייגות:** מיקרוסופט אינה רואה ב‑UAC באותו משתמש גבול אבטחה. אבל `docs/UPDATES.md` טוען
להגנה הזו בדיוק, ולכן היא צריכה להתקיים או שהטענה צריכה לרדת.

### S3 — מחיקת ארכיון תיק בלי הכלה (בינונית; גבוהה עם S1)

**איפה:** `ApiEndpoints.cs:1646-1650` → `CaseArchive.Delete` (`:784-795`) → `DirectoryFor`
→ `SanitiseKey` (`:777-781`). `SanitiseKey` רק *מסיר* תווים שווינדוס אוסר בשם קובץ. ההערה
ב‑`:194-197` אומרת בעצמה ש‑`..` שורד. `OpenableFolderFor` (`:198`) עושה בדיקת הכלה;
`Delete`, `DirectoryFor`, `SizeOnDisk` ו‑`CaseReadableCopy.Write` אינם עושים אותה. הנתיב גם
אינו בודק שהתיק קיים ב‑`cases`.

**התרחיש:** `DELETE /api/cases/..:/archive`. ‏`:` מוסר, נשאר `..`, ו‑`archive\..` הוא
`AppPaths.Root`. הוא נמחק רקורסיבית, אחרי שדגלי read-only נוקו: הארכיון, ההגדרות, הטיוטות
ויומני הגישה. גם `*` או `|` לבד מוחקים את `archive\` כולה.

### S4 — אריזת הגשה כותבת לנתיב שבחר הלקוח (בינונית; גבוהה עם S1)

**איפה:**
- `PUT /api/submissions/drafts/{id}` (`ApiEndpoints.cs:1684-1691`) שומר את ה‑JSON של הלקוח
  כמות שהוא, כולל `Files[].OriginalName` ו‑`Files[].Id`.
- `TrimName` (`DraftFileStore.cs:104-110`) מנקה שמות רק בהעלאה.
- `SubmissionPackager.UniquePath` (`:102`) מריץ `Path.Combine(directory, attached.OriginalName)`
  בלי ניקוי. שם מוחלט מחליף את הבסיס; `..\..\` יוצא ממנו.
- מזהה הטיוטה סובל מאותה בעיה כמו S3. `DraftFileStore.RemoveAll` מוחק
  `GetDirectoryName(DirectoryFor(id))`, כרגע בלי קוראים.

**התרחיש:** מעלים קובץ לטיוטה, מחזירים אותה ב‑PUT עם
`OriginalName = "C:\Users\…\Start Menu\Programs\Startup\a.bat"`, וקוראים ל‑`/package`.
`File.Copy` כותב לשם בייטים שבחר התוקף, והם ירוצו בכניסה הבאה.

### S5 — דפדפן הכרטיס מגיש את התעודה לכל שרת (בינונית)

**איפה:** `WebView2PortalBrowser.cs:289-341`. עבור `Card`, `ClientCertificateRequested` בוחר
את הכרטיס מתוך `MutuallyTrustedCertificates`. `args.Host` נרשם ליומן אך אינו נבדק מול
`PortalRoots.IsCourtHost`. רק מנוע ההזדהות הלאומית מחזיק `NavigationStarting` guard (`:350`).
במצב נסתר, `NewWindowRequested` (`:393-399`) טוען כל חלון קופץ לתוך אותו מנוע, עם התעודה.
זה מפר את עקרון §7: רשימת היתר, לא רשימת חסימה.

**התרחיש:** הפניה, קישור מוזרק או סקריפט צד שלישי בפורטל שולחים את הדפדפן הנסתר
ל‑`https://attacker.example`. השרת שם מבקש תעודה ומפרסם את ה‑DN של רשות האישורים הישראלית.
אם ה‑PIN שמור במטמון של רכיב הכרטיס, הכרטיס חותם בשקט על לחיצת היד מול התוקף. התוקף לומד
את זהות עורך הדין, כולל הת"ז שבנושא התעודה. אם ה‑PIN אינו שמור, נפתחת בקשת PIN בלתי צפויה.

גם הקוראים (`ReadGrid` ודומיו) עלולים לרוץ על מקור זר ולשמור את התוצאה כאילו באה מנט המשפט.

קשורים:
- `WebView2PortalBrowser.cs:742-750` — המטפל בחלון הקופץ חוזר בלי `Handled` כשאין התאמה,
  ולכן Chromium מציג את בורר התעודות הנייטיבי.
- `SchannelSoapTransport.cs:30-50` — ראו S16.

### S6 — WebView הראשי בלי רשימת היתר לניווט (בינונית)

**איפה:** `MainWindow.xaml.cs:495-522`. אין `NavigationStarting`/`FrameNavigationStarting`
ואין `ClientCertificateRequested`. ההערה ב‑`:519` מבטיחה ש"קישורים חיצוניים מטופלים במפורש,
עם אישור", אבל לא נמצא קוד כזה. `LoopbackGuard.cs:109-112` מקבל בקשה בלי `Origin`.

**התרחיש:** קישור בתוך מסמך שהוגש (PDF או HTML) מנווט את המסגרת לאתר חיצוני. הדף שם לומד
את הפורט מה‑Referer ושולח `<img src="http://127.0.0.1:PORT/api/documents/123/content">`.
לבקשת GET של משאב אין `Origin`, הטוקן מוזרק, והבקשה עוברת. מדיניות אותו המקור חוסמת את
קריאת התשובה, אבל הבקשה מפעילה קריאת SOAP חיה עם הכרטיס. כך נשלפים מסמכים בשם עורך הדין
ונרשמים ביומן הגישה של בית המשפט. אפשר גם להחליף את ממשק התוכנה בדף מתחזה, או להציג את
בורר התעודות עם הכרטיס. **לא אומת:** שהמציג אכן מנווט את המסגרת ולא פותח חלון חדש.

### S7 — מניפסט ישן הוא "מעודכן" (בינונית)

**איפה:** `UpdateService.cs:319-338`, `ReleaseManifest.cs:226-231`. מניפסט חתום שמציע גרסה
שווה לגרסה המותקנת או נמוכה ממנה מוצג כ‑`UpToDate`. אין תאריך תפוגה חתום. מי ששולט בריפו
השחרורים או ב‑`UpdateFeedUrl` יכול להגיש מניפסט ישן ולהקפיא התקנות לפני תיקון אבטחה, כשהמסך
אומר "מעודכן". זה מפר את עקרון §7: "כשל בבדיקת עדכון אינו 'מעודכן'". שנמוך (downgrade) נחסם
כראוי.

### S8 — אין Authenticode (בינונית)

אין `SignTool=` ב‑`installer/ahabal.iss`, ואין signtool בשום סקריפט. ההתקנה הראשונה נשענת על
HTTPS של GitHub בלבד. חמור מזה, חלון ה‑UAC של כל עדכון מציג "מפרסם לא ידוע". זה מרגיל את
עורך הדין לאשר בדיוק את החלון שתוכנה זדונית מייצרת כשהיא מריצה `runas` על
`AhabalHaMishpat.exe` משלה.

### S9 — מפתח החתימה כ‑PEM לא מוצפן (בינונית)

`scripts/release-crypto.cs:49` (`ExportECPrivateKeyPem`) ו‑`new-release-key.ps1:92-100` — ACL
של בעלים בלבד, בלי סיסמה ובלי DPAPI. על אותו מחשב ובאותו משתמש רצים `npm install`, שחזור
NuGet וסשנים של Claude עם גישה למעטפת. כל אחד מהם יכול לקרוא את המפתח. זה עוגן האמון
היחיד, ואין לו מסלול ביטול.

### S10 — תיקיית העדכונים זזה עם הארכיון (בינונית)

`UpdateApplier.cs:111-118, 152-167`; `AppPaths.cs:101`. `UpdatesDirectory` יושבת תחת `Root`
הניתן להזזה. בהתקנה שהמשתמש יכול לכתוב אליה, ההפעלה הבאה מריצה את
`updates\staged\AhabalHaMishpat.exe` על סמך `state.json` בלבד. אם הארכיון הועבר ל‑`D:\Ahabal`,
תיקיות שם יורשות בדרך כלל Authenticated Users: Modify. משתמש מקומי אחר יכול להחליף את
הקובץ ולהריץ קוד כעורך הדין.

### S11 — ת"ז אמיתית בריפו (בינונית — פרטיות)

מספר ת"ז תקין, יחד עם השם המלא, מופיע ב‑`src/Ahabal.Core/Security/CertificateResolver.cs:35,200,282,290`,
ב‑`tests/Ahabal.Core.Tests/CardCertificateDisplayTests.cs:21-32,86` וב‑`PortalIdentityTests.cs:49-50`.
הוא נכנס בקומיטים `316defb` ו‑`beb59c1`. ‏gitleaks אינו מזהה ת"ז. ה‑`.gitignore` עצמו אומר
שהריפו "לעולם לא" יישא ת"ז. אם הריפו ציבורי, או יהפוך לציבורי, זו דליפה.

### S12 — קריאה שנכשלה נכתבת מעל נתונים טובים (נמוכה — שלמות)

`ProtectedStore.Read` (`:57-75`) מחזיר `null` על `CryptographicException`/`JsonException`.
`CaseStore`, `WatchStore`, `SubmissionStore` ו‑`CaseArchive.Load` מתייחסים לזה כריק, והשמירה
הבאה דורסת את הקובץ האמיתי. זה מפר את עקרון §7: "קריאה גרועה לא מוחקת קריאה טובה".
בנוסף, אין `Flush(true)` לפני `File.Move`.

### S13 — תיקיית נתונים מותאמת בלי ACL (נמוכה)

`AppPaths.SetRoot` ו‑`SetupEndpoints.cs:32-58` מקבלים כל נתיב מלא, כולל UNC. אין
`SetAccessControl` בשום מקום. הארכיון (PDF, `תיק.md`, `case.json`) נשמר בטקסט גלוי, כמתועד
ב‑`PRIVACY.md`. על כונן משני הוא יורש ACL שמאפשר בדרך כלל קריאה למשתמשים מקומיים אחרים.

### S14 — ת"ז ונושאי תעודות ביומנים (נמוכה)

- `PortalCollectMode.cs:49`, `PortalRecordMode.cs:56` ו‑`PortalDescribeMode.cs:69` כותבים את
  הת"ז ליומני טקסט.
- `PortalRecorder.cs:117,175` שומר גופי בקשות ותגובות מלאים, ובהם חומר חסוי.
- `PortalRecorder.cs:107` מסנן בעזרת `Contains("court.gov.il")`.
- `LastCertificateProblem` (`WebView2PortalBrowser.cs:331`) מכניס לאבחון את נושאי כל התעודות.

### S15 — הורדות לא צפויות בדפדפנים הנסתרים (נמוכה)

`WebView2PortalBrowser.cs:1107-1145`: `DownloadStarting` קיים רק בזמן `DownloadAsync`, ולוקח
את *ההורדה הבאה*, יהיה ה‑URI שלה אשר יהיה. בכל זמן אחר, הורדה שדף יזם נשמרת בשקט
ב‑Downloads.

### S16 — SOAP: הפניות ו‑DTD (נמוכה)

- `SchannelSoapTransport.cs:47-50`: `AllowAutoRedirect` נשאר `true`, ו‑`LocalCertificateSelectionCallback`
  מחזיר את הכרטיס לכל host.
- `ResponseUnwrapper.cs:32-36`: `XmlDocument.LoadXml` בלי `DtdProcessing.Prohibit`. אין XXE ב‑.NET 10,
  אבל "billion laughs" אפשרי. `DocumentStreamReader` כבר עושה את זה נכון.

### S17 — מגבלות גודל (נמוכה)

- `UpdateService.cs:643-652`: `ReadAsByteArrayAsync` עד 2GB, ורק אחר כך בדיקת 64KB.
- `ElevatedUpdate.cs:207`: `File.ReadAllText` בלי גבול.
- `UpdatePackage.cs:487-499`: אין מגבלה על גודל כולל או על מספר רשומות, ושם רשומה כמו `a:b`
  יכתוב ADS.
- `AhabalHost.cs:917`: גוף בקשה של 200MB לכל נקודת קצה.
- `PngPdfWriter.cs:125-131`: גלישת int ב‑`dataStart + length`.

### S18 — פרטי שגיאה (נמוכה)

`ApiEndpoints.cs:625` מחזיר `ex.Message`, שיכול לכלול נתיבים. `WebApplication.CreateBuilder()`
(`AhabalHost.cs:902`) יפעיל את דף השגיאות למפתחים, עם stack trace, אם
`ASPNETCORE_ENVIRONMENT=Development` מוגדר במכונה.

### S19 — טוקנים ופורטים (נמוכה)

`LoopbackGuard.cs:118-150`: מפתח האינטגרציה תקף בפורט ה‑UI, וטוקן ההפעלה תקף בפורט הקבוע.
בדיקת ההיקף מנטרלת את זה היום, אבל זה לא העיצוב המוצהר. `ExpectedHost` הוא `null` עד
`AhabalHost.cs:863`, ואז בדיקת ה‑Host מדולגת. אין בדיקה ששולחת `Host` זר או `Origin: null`.

### S20 — CI (נמוכה)

`.github/workflows/release.yml` רץ עם `contents: write` ומשתמש ב‑`softprops/action-gh-release@v2`.
‏`ci.yml` משתמש ב‑`gitleaks/gitleaks-action@v2`. שתיהן תגיות צפות. מי שמשתלט על הפעולה מקבל
כתיבה לריפו. בנוסף, `release.yml` מפרסם exe לא חתום ל‑GitHub Releases, וזה ערוץ הפצה מקביל
שאינו עובר את המניפסט החתום.

### S21 — שונות (מידע)

- `ProtectedStore.cs:20-25`: ה‑entropy של DPAPI הוא מחרוזת קבועה ופומבית. היא *אינה* מונעת
  מתוכנה אחרת באותו משתמש לפענח, בניגוד להערה בקוד.
- כותרות ושמות תיקים מבית המשפט נכתבים כמות שהם ל‑`תיק.md`, ש‑Claude קורא. זה ערוץ
  להזרקת פרומפט. SKILL.md צריך לומר שתוכן הקבצים הוא נתונים, לא הוראות.
- `PinPromptPlacement.cs:81`: `AllowSetForegroundWindow(ASFW_ANY)` מאפשר לכל תהליך לקפוץ
  לחזית בזמן ההמתנה ל‑PIN, וזה מקל על חלון PIN מתחזה. עדיף לתת את ה‑PID של msedgewebview2.
- `PortalDocuments.cs:238`: `IsReadOnlyName` היא רשימת היתר לפי תחילית.
- מנוע ההזדהות הלאומית משאיר את `IsGeneralAutofillEnabled` ו‑`IsPasswordAutosaveEnabled` דלוקים.
- `SignatureVariant` מתיר RSA‑SHA1, בגלל תאימות עם השרת.
- `npm audit --omit=dev`: 0 בעיות. ‏6 בעיות בתלויות פיתוח (vite, ‏vitest/tinypool, ‏undici),
  שרלוונטיות רק ל‑`vite dev`. ‏`dotnet list package --vulnerable` לא הורץ, כי אין dotnet בסביבה.

---

## תוכנית התיקון

כל שלב הוא PR נפרד, עם בדיקות לצד הקוד. הסדר נקבע לפי השרשרת: קודם סוגרים את נקודת הכניסה
(S1), אחר כך את מה שהיא מאפשרת.

### שלב 1 — לסגור את השרשרת (מיד, לפני השחרור הבא)

**1א. מסמכים לעולם אינם מקור פעיל (S1)**
- `ContentTypeFor` בשני הקבצים: `html`/`htm`, וכל מה שאינו `pdf`/`png`/`jpeg`/`txt`, יוגש
  כ‑`application/octet-stream` עם `Content-Disposition: attachment`. רשימת היתר של סוגים
  שמוצגים inline, ולא רשימה של סוגים מסוכנים.
- middleware חדש ב‑`AhabalHost` שמוסיף `X-Content-Type-Options: nosniff` לכל תשובה.
- לכל תשובת `/content` תתווסף הכותרת
  `Content-Security-Policy: sandbox; default-src 'none'; img-src data:; style-src 'unsafe-inline'`.
  הכותרת הזו מבטלת סקריפט גם אם הסוג הוחמץ.
- ה‑CSP של ה‑SPA יישלח ככותרת HTTP, ולא רק כ‑meta. ‏`frame-ancestors` אינו נאכף מ‑meta.
- `sandbox` על ארבעת ה‑iframes. נבדוק על ווינדוס שמציג ה‑PDF של Chromium עובד עם
  `sandbox="allow-same-origin"`; לעולם לא `allow-scripts`.
- **הקשחה נוספת:** ב‑`WebResourceRequested`, להזריק את הטוקן רק לבקשות שמקורן במסמך ה‑SPA
  עצמו. דרך אפשרית: לסרב בשרת לבקשות API שמגיעות עם `Sec-Fetch-Dest: iframe` או `document`
  מנתיב `/content`. לחלופין, להגיש מסמכים ממקור נפרד (פורט שני) שלעולם אינו מקבל את הטוקן,
  ולהנפיק להם URL חד‑פעמי. זו ההגנה העמוקה.
- **בדיקות:** תשובת `/content` עבור `.html` היא `attachment` + `nosniff` + `CSP: sandbox`.
  בדיקת vitest שכל `<iframe>` ב‑`web/src` נושא `sandbox`.

**1ב. הכלה לכל נתיב שנבנה ממפתח (S3, S4)**
- פונקציה אחת, `SafePath.Within(root, segment)`, שתחליף את ההעתקים הפזורים:
  `GetFullPath` + `StartsWith(root + separator)`, דחיית ריק/`.`/`..`/נקודות ורווחים בסוף/שמות
  התקן (`CON`, `NUL`, ‏`COM1`…), ודחיית `:`.
- `CaseArchive.DirectoryFor`, `CaseReadableCopy`, `PublicStore.DocumentsDirectoryFor`,
  `DraftFileStore.DirectoryFor` — כולם דרכה.
- ולידציה לפי רשימת היתר ל‑`storageKey` (שלוש הצורות של `CaseKey.StorageKey`) ולמזהי טיוטה
  (GUID), עוד בנתיב, עם 404.
- `DELETE /cases/{k}/archive` ידרוש `cases.Find(k)`.
- `PUT /submissions/drafts/{id}` ישמור את `Files` מהטיוטה השמורה ויתעלם מהרשימה של הלקוח.
- `SubmissionPackager.UniquePath`: `Path.GetFileName` + ניקוי + בדיקת הכלה.
- **בדיקות:** `..:`, `..`, `*`, `C:\x`, `..\..\x`, `CON` נדחים בכל אחת מהפונקציות. האריזה
  לעולם אינה כותבת מחוץ לתיקייה.

**1ג. רשימות היתר לניווט בכל WebView (S5, S6, S15)**
- דפדפן הכרטיס: ב‑`ClientCertificateRequested`, ‏`if (!PortalRoots.IsCourtHost(...)) Cancel`.
  עדיף רשימה מדויקת של המארחים שמבקשים תעודה בפועל.
- `NavigationStarting` + `FrameNavigationStarting` בסגנון מנוע ההזדהות הלאומית, גם למנוע
  הכרטיס וגם לציבורי.
- `NewWindowRequested` במצב נסתר יבדוק `IsCourtHost(args.Uri)` לפני שהוא טוען.
- המטפל בחלון הקופץ (`:742`): אותה לוגיקה כמו המטפל הראשי, ותמיד `Handled = true`.
- WebView הראשי: `NavigationStarting`/`FrameNavigationStarting` שמבטלים כל יעד שאינו הבסיס
  (או `blob:` של המציג), ו‑`ClientCertificateRequested` שמבטל תמיד.
- `DownloadStarting` קבוע בכל מנוע נסתר, שמבטל כל הורדה לא צפויה. ב‑`DownloadAsync` הוא יבדוק
  שה‑URI הוא המבוקש ושהוא `IsCourtHost`.
- SOAP (S16): `AllowAutoRedirect = false`. ‏`LocalCertificateSelectionCallback` יחזיר את הכרטיס
  רק כש‑`targetHost` הוא מארח השירות.
- **בדיקות:** בדיקות יחידה למחלקת מדיניות ניווט (`NavigationPolicy.IsAllowed(kind, uri)`) שאינה
  תלויה ב‑WebView2, כולל `evil-court.gov.il`, `court.gov.il.evil.com`, http, ‏`javascript:`.
  צ'קליסט חי ב‑`LIVE-VERIFICATION.md`.

**1ד. הסרת הת"ז מהריפו (S11)**
- להחליף בכל המקומות ת"ז סינתטית תקינה (למשל `000000018`, `123456782`, שכבר בשימוש)
  ושם בדוי.
- להוסיף כלל gitleaks מותאם (`.gitleaks.toml`) לרצף של תשע ספרות אחרי `ID_`/`ת"ז`, ולבדוק את
  ספרת הביקורת בבדיקת xunit שסורקת את `src`/`tests`.
- **החלטה של גיא:** האם לשכתב היסטוריה (`git filter-repo`) — רק אם הריפו ציבורי או יהפוך
  לכזה. שכתוב מחייב force-push ותיאום עם כל עותק.

### שלב 2 — ערוץ העדכונים והשרשרת לייצור (לפני הגרסה שאחריה)

**2א. צעד מוגבה מוקשח (S2)**
- המלצה: עוזר קטן ונפרד, `AhabalUpdater.exe` ב‑NativeAOT, שיושב ב‑Program Files, בלי חילוץ
  עצמי ובלי runtime, והוא היחיד שמועלה.
- מינימום אם לא: `IncludeNativeLibrariesForSelfExtract=false` (ה‑DLL‑ים ליד ה‑exe
  ב‑Program Files), `<StartupHookSupport>false</StartupHookSupport>`, ובתחילת `Run` סירוב אם
  `DOTNET_STARTUP_HOOKS`/`CORECLR_*`/`DOTNET_ADDITIONAL_DEPS` מוגדרים. הסירוב חלקי, כי
  ה‑profiler נטען לפני `Main`, ולכן העוזר הנפרד עדיף.
- לעדכן את `docs/UPDATES.md` כך שיתאר בדיוק מה מוגן.

**2ב. Authenticode (S8)**
- תעודת חתימת קוד (Azure Trusted Signing או OV).
- `SignTool=` ב‑Inno, וחתימה של ה‑exe ב‑`release.ps1` לפני ה‑hash.
- `ElevatedUpdate.Run` ידרוש שהחבילה חתומה באותו חותם כמו הקובץ הרץ.

**2ג. תפוגה וזהות במניפסט (S7)**
- שדות חתומים: `expiresAt`, ‏`product: "ahabal"`, ‏`channel: "stable"`. מניפסט שפג תוקפו הוא
  `Failed`, לא `UpToDate`.
- גרסה מוצעת נמוכה מהמותקנת היא חריגה (`Failed` עם הסבר), לא "מעודכן".
- `release.ps1` יקבע תפוגה, למשל 90 יום, ויזכיר לחתום מחדש לפני שהיא מגיעה.

**2ד. מפתח החתימה (S9)**
- עדיף: מפתח שאינו ניתן לייצוא, על YubiKey PIV / כרטיס, דרך `ECDsaCng`.
- לפחות: `ExportEncryptedPkcs8PrivateKeyPem` עם סיסמה שמוקלדת בזמן החתימה.
- סבב מפתחות: `TrustedPublicKeys` מחזיק כבר עכשיו מפתח שני, גיבוי לא מקוון, כדי שיהיה לאן
  לעבור אם הראשון נחשף.

**2ה. תיקיית העדכונים (S10, S17)**
- `UpdatesDirectory` תמיד תחת `%LOCALAPPDATA%`, בלי קשר ל‑`Root`.
- hash חוזר של הקובץ המוכן מול רשימה חתומה, מיד לפני ההרצה.
- `MaxResponseContentBufferSize = 64KB` לבקשת המניפסט, `ReadBounded` גם לחתימה, ומגבלת גודל
  כולל ומספר רשומות ב‑zip. דחיית `:` בשמות רשומות.

**2ו. CI (S20)**
- להצמיד את כל הפעולות ל‑SHA מלא, ו‑Dependabot ל‑`github-actions`.
- להחליט אם `release.yml` נחוץ בכלל, כשהפרסום מתבצע רק מהמחשב של גיא. אם כן, להוריד את
  ה‑exe הלא חתום מ‑Releases, או לסמן אותו בבירור.

### שלב 3 — הקשחה (שוטף)

| נושא | פעולה |
|---|---|
| S12 | קריאה שנכשלה: שינוי שם ל‑`*.unreadable-<תאריך>`, באנר, ולא דריסה. `Flush(true)` לפני `File.Move`. בדיקה: קובץ פגום שורד אחרי `Persist` |
| S13 | ב‑`SetRoot`: ‏ACL מוגן — רק המשתמש, SYSTEM ו‑Administrators, בלי ירושה. סירוב ל‑UNC ואזהרה על כונן נשלף. `data-location` יקבל רק נתיב שחזר מ‑`pick-folder`, עם nonce מהשרת |
| S14 | מיסוך ת"ז (3 ספרות אחרונות) בכל `Say`, ‏thumbprint במקום נושא ב‑`LastCertificateProblem`, `IsCourtHost` במקליט, אזהרה לפני הקלטה, והקלטה מוצפנת ב‑DPAPI |
| S17 | גבול גוף בקשה כללי של 1MB, ו‑200MB רק לנקודת ההעלאה. תיקון הבדיקה ב‑`PngPdfWriter` |
| S18 | `EnvironmentName = Production` קבוע ב‑`WebApplicationOptions`, ‏`UseExceptionHandler` עם JSON כללי, בלי `ex.Message` בתשובות |
| S19 | קשירת כל טוקן ל‑`Connection.LocalPort`. כשל סגור כש‑`ExpectedHost` הוא `null`. בדיקות ל‑`Host: evil.example` ול‑`Origin: null` ב‑`LocalApiIntegrationTests` |
| S6 | בשרת: סירוב לבקשה עם `Sec-Fetch-Site` שאינו `same-origin`/`none`. הפיכת GET שמפעיל רשת (שליפת מסמך מבית המשפט) ל‑POST, או דרישת כותרת מותאמת שמפעילה preflight |
| S21 | תיקון ההערה על entropy ב‑`ProtectedStore`. שורה ב‑SKILL.md על נתונים ולא הוראות. ‏`AllowSetForegroundWindow` ל‑PID מסוים. רשימת שמות מדויקת ב‑`IsReadOnlyName`. כיבוי autofill במנוע הלאומי. `DtdProcessing.Prohibit` ב‑`ResponseUnwrapper`. ‏`npm audit fix` לתלויות הפיתוח |

### בדיקה שמונעת חזרה

- **בדיקת אינטגרציה "מסמך עוין":** מגישים מהפיקסצ'ר מסמך `.html` עם סקריפט, ומוודאים
  שהתשובה היא `attachment` + `CSP: sandbox`. בלעדיה S1 יחזור בפעם הבאה שמישהו "יתקן" צפייה
  ב‑HTML.
- **בדיקת מדיניות:** כל נתיב API שמקבל `{storageKey}` או `{id}` נבדק אוטומטית עם `..:`. רפלקציה
  על `EndpointDataSource` מבטיחה שנתיב חדש לא ידלג על הבדיקה.
- **ב‑§7 של STATUS.md:** עיקרון חדש — "**תוכן שהגיע מבחוץ לעולם אינו פעיל במקור
  האפליקציה.**"

## מה לא נבדק

- הרצה בפועל על ווינדוס: UAC, החילוץ של single-file, שמות קבצים עם `:`, מציג ה‑PDF תחת
  `sandbox`.
- האם נט המשפט מעביר קבצי HTML.
- `dotnet list package --vulnerable`.
- תסריט הרצה חי מול הפורטל לבדיקת ניווט מחוץ ל‑court.gov.il.
