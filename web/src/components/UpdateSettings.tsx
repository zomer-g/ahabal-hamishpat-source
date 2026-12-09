import { useCallback, useEffect, useId, useRef, useState, type ReactNode } from "react";
import { Link } from "react-router-dom";

import { ErrorState } from "./Feedback";
import { HDate } from "./Num";
import { KIND_LABEL, entryFor } from "../changelog/changelog";
import { api, type AppSettings, type UpdateAccess, type UpdateSnapshot } from "../lib/api";

/**
 * The update channel, explained and inspectable.
 *
 * The banner covers a contact while it is happening. This covers the rest: who would be
 * contacted, when it last happened, what came of it, what is signed and by which key — and
 * the full list of every contact this machine has ever made, which is the part that survives
 * nobody having been at the screen when the check ran.
 *
 * Nothing here contacts anyone except the one button that says it will.
 */
export function UpdateSettings({
  settings,
  onChange,
}: {
  settings: AppSettings;
  onChange: (patch: Partial<AppSettings>) => void;
}) {
  const [snapshot, setSnapshot] = useState<UpdateSnapshot | null>(null);
  const [log, setLog] = useState<UpdateAccess[] | null>(null);
  const [logFile, setLogFile] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const autoId = useId();
  const feedId = useId();

  const refresh = useCallback(async () => {
    try {
      const [next, entries] = await Promise.all([api.updates.get(), api.updates.log(100)]);
      setSnapshot(next);
      setLog(entries.entries);
      setLogFile(entries.file);
    } catch {
      // The local host being unreachable is reported by the screen around this one.
    }
  }, []);

  const saved = useRef(refresh);
  saved.current = refresh;

  useEffect(() => {
    void saved.current();
    const timer = window.setInterval(() => void saved.current(), 3000);
    return () => window.clearInterval(timer);
  }, []);

  const run = async (action: () => Promise<unknown>) => {
    setBusy(true);
    try {
      await action();
    } finally {
      setBusy(false);
      void refresh();
    }
  };

  // What this build says about itself. From the build, not from the release host, so it is
  // there on a machine that has never checked for updates.
  const installed = entryFor(snapshot?.currentVersion);

  return (
    <section className="card settings-section" id="updates">
      <h2>עדכוני התוכנה</h2>

      <p className="prose">
        זו הפנייה היחידה שהתוכנה עושה לרשת בלי שביקשתם — היא בודקת פעם ביום, בעליית התוכנה,
        אם פורסמה גרסה חדשה. <strong>בכל פנייה כזו מופיעה הודעה בראש המסך</strong> עם הכתובת
        שאליה היא פונה, וכל פנייה נרשמת ברשימה שלמטה, גם כשאיש לא צפה במסך.
      </p>

      <dl className="update-facts">
        <Fact label="הגרסה המותקנת">
          <bdi className="num">{snapshot?.currentVersion ?? "—"}</bdi>
          {installed && <> · {KIND_LABEL[installed.kind]}</>}
        </Fact>
        <Fact label="נבדק מול">
          <bdi className="num">{snapshot?.feedHost ?? "—"}</bdi>
        </Fact>
        <Fact label="בדיקה אחרונה">
          {snapshot?.lastCheckAt ? <HDate value={snapshot.lastCheckAt} withTime /> : "טרם נבדק"}
        </Fact>
        <Fact label="תוצאה">{outcomeText(snapshot)}</Fact>
      </dl>

      {installed && <p className="prose">{installed.summary}</p>}
      <p className="prose">
        <Link to="/versions">מה השתנה בכל גרסה</Link>
      </p>

      {/* A note above the facts rather than instead of them — the same rule the case
          screens follow. A version that could not be checked still shows when it last was. */}
      {snapshot?.channelProblem && <p className="field-help">{snapshot.channelProblem}</p>}

      {snapshot?.applyProblem && (
        <ErrorState>{snapshot.applyProblem}</ErrorState>
      )}

      {snapshot?.stagedVersion && (
        <p className="prose">
          גרסה <bdi className="num">{snapshot.stagedVersion}</bdi> הורדה, נבדקה מול החתימה
          והיא מוכנה. <strong>היא תותקן בהפעלה הבאה של התוכנה.</strong>
          {snapshot.stagedKeyFingerprint && (
            <>
              {" "}נחתמה במפתח <bdi className="num">{snapshot.stagedKeyFingerprint}</bdi>.
            </>
          )}
        </p>
      )}

      {/* The notes open with "תיקוני באגים בלבד" or "כולל יכולות חדשות": release.ps1 writes
          them that way, so even an installation that predates this screen says which it is. */}
      {snapshot?.offeredNotes && snapshot.stagedVersion && (
        <p className="prose">{snapshot.offeredNotes}</p>
      )}

      {snapshot?.appliedVersion && snapshot.appliedAt && (
        <p className="field-help">
          עודכן לאחרונה לגרסה <bdi className="num">{snapshot.appliedVersion}</bdi> ב־
          <HDate value={snapshot.appliedAt} withTime />.
        </p>
      )}

      <div className="field">
        <label className="confirm-label" htmlFor={autoId}>
          <input
            id={autoId}
            type="checkbox"
            checked={settings.autoCheckForUpdates}
            onChange={(e) => onChange({ autoCheckForUpdates: e.target.checked })}
          />
          <span>בדקו אוטומטית אם קיימת גרסה חדשה</span>
        </label>
        <p className="field-help">
          מופעל כברירת מחדל. כשזה כבוי התוכנה לא פונה לשום שרת מיוזמתה, ועדכון יגיע רק
          בלחיצה על הכפתור שלמטה.
        </p>
      </div>

      <div className="wizard-actions">
        <button
          type="button"
          className="btn-secondary"
          disabled={busy || !snapshot?.channelConfigured || snapshot?.contacting != null}
          onClick={() => void run(api.updates.check)}
        >
          בדוק עכשיו
        </button>

        {snapshot?.stagedVersion && (
          <>
            <button
              type="button"
              className="btn-primary"
              disabled={busy}
              onClick={() => void run(api.updates.restart)}
            >
              הפעל מחדש והתקן
            </button>
            {/* The counterpart to a channel that fetches on its own: whatever it fetched,
                the lawyer can be rid of without installing it. */}
            <button
              type="button"
              className="btn-secondary"
              disabled={busy}
              onClick={() => void run(api.updates.discard)}
            >
              מחק את הגרסה שהורדה
            </button>
          </>
        )}
      </div>

      <details className="explain">
        <summary>איך התוכנה יודעת שהעדכון הגיע ממני ולא ממישהו אחר?</summary>
        <div className="field-help">
          <p>
            כל פרסום גרסה נחתם במפתח פרטי שנמצא רק אצל מפתח התוכנה — לא בשרת, לא במאגר הקוד
            ולא במחשב הזה. התוכנה מאמתת את החתימה מול מפתח ציבורי שמוטבע בקובץ ההרצה עצמו,
            <strong> לפני</strong> שהיא קוראת את תוכן הקובץ, ואחר כך מוודאת שטביעת האצבע של
            החבילה שהורדה זהה לזו שנחתמה.
          </p>
          <p>
            המשמעות: מי שישתלט על שרת השחרורים, על החשבון שמאחוריו או על הרשת בדרך — עדיין
            לא יוכל להתקין כאן דבר, כי אין בידיו את המפתח. <strong>אין אפשרות "התקן בכל
            זאת"</strong>: כפתור כזה הוא בדיוק ערוץ בלי חתימה.
          </p>
          <p>
            התוכנה גם לעולם לא תתקין גרסה ישנה יותר מזו המותקנת, גם אם היא חתומה כהלכה.
          </p>
        </div>
      </details>

      <details className="explain">
        <summary>מה נשלח בבדיקה?</summary>
        <div className="field-help">
          <p>
            בקשת <bdi className="num">GET</bdi> לשתי כתובות קבועות, בלי עוגיות, בלי מזהה
            ובלי שום פרמטר. השדה היחיד שמזהה משהו הוא שם התוכנה ומספר הגרסה שלה. כלומר: מי
            שמפעיל את השרת יכול לדעת שעותק של התוכנה בגרסה מסוימת חיפש גרסה חדשה — ולא מי
            אתם, לא אילו תיקים פתוחים אצלכם, ולא דבר שקשור לכרטיס החכם.
          </p>
        </div>
      </details>

      <details className="explain">
        <summary>
          כל הפניות לשרת מהמחשב הזה
          {log && log.length > 0 && <> ({log.length})</>}
        </summary>
        <div className="field-help">
          <p>
            נשמר גם כקובץ טקסט רגיל, כדי שאפשר יהיה לקרוא אותו בלי התוכנה הזו:{" "}
            {logFile && <bdi className="num is-path">{logFile}</bdi>}
          </p>

          {log === null ? (
            <p>טוען…</p>
          ) : log.length === 0 ? (
            <p>התוכנה מעולם לא פנתה לשרת העדכונים מהמחשב הזה.</p>
          ) : (
            <div className="table-scroll">
              <table>
                <caption className="sr-only">
                  פניות לשרת העדכונים, מהאחרונה לראשונה
                </caption>
                <thead>
                  <tr>
                    <th scope="col">מתי</th>
                    <th scope="col">כתובת</th>
                    <th scope="col">תוצאה</th>
                  </tr>
                </thead>
                <tbody>
                  {log.map((entry, index) => (
                    <tr key={`${entry.at}-${index}`}>
                      <td>
                        <HDate value={entry.at} withTime />
                      </td>
                      <td>
                        <bdi className="num is-path">{entry.url}</bdi>
                      </td>
                      <td>
                        {entry.outcome}
                        {entry.bytes > 0 && (
                          <>
                            {" · "}
                            <bdi className="num">{size(entry.bytes)}</bdi>
                          </>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      </details>

      <div className="field">
        <label htmlFor={feedId}>כתובת מקור העדכונים</label>
        <input
          id={feedId}
          type="text"
          dir="ltr"
          value={settings.updateFeedUrl ?? ""}
          placeholder={snapshot?.feedHost ?? ""}
          onChange={(e) => onChange({ updateFeedUrl: e.target.value || null })}
        />
        <p className="field-help">
          השאירו ריק כדי להשתמש בכתובת המובנית. שינוי כאן לא מרחיב את מה שיותקן: החתימה
          נבדקת מול מפתח שמוטבע בתוכנה, ולכן כתובת אחרת יכולה למסור רק גרסאות של אותו מפתח.
        </p>
      </div>
    </section>
  );
}

/**
 * A transfer size, in the unit that says something about it.
 *
 * The two entries in this log differ by five orders of magnitude — a manifest is a few
 * hundred bytes, a package is seventy-odd megabytes — so a single unit renders one of them
 * as noise. Rounded to KB, a 412-byte check read "0 KB", which says a contact happened and
 * nothing came back.
 */
function size(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <>
      <dt>{label}</dt>
      <dd>{children}</dd>
    </>
  );
}

/**
 * The outcome in words.
 *
 * The one line here that matters: a check that failed is never rendered as a check that
 * found nothing. They are both "no update to install", and only one of them means this
 * installation is current — saying so on the strength of a request that never completed is
 * a promise made on no evidence.
 */
function outcomeText(snapshot: UpdateSnapshot | null): ReactNode {
  if (!snapshot) return "—";

  if (snapshot.lastOutcome === "Failed") {
    return (
      <span className="sync-failed">
        הבדיקה לא הושלמה{snapshot.lastProblem ? ` — ${snapshot.lastProblem}` : ""}
      </span>
    );
  }

  if (snapshot.lastOutcome === "Never") return "טרם נבדק מהמחשב הזה";

  if (snapshot.lastOutcome === "Available" || snapshot.stagedVersion) {
    return (
      <>
        קיימת גרסה <bdi className="num">{snapshot.stagedVersion ?? snapshot.offeredVersion}</bdi>
      </>
    );
  }

  return "הגרסה המותקנת היא העדכנית ביותר";
}
