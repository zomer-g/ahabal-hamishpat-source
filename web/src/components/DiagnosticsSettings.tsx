import { useEffect, useState } from "react";

import { HDate } from "./Num";
import { api, type DiagnosticsState } from "../lib/api";

function size(bytes: number): string {
  if (bytes < 1024) return `${bytes} בתים`;
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

/**
 * A diagnostic recording, for a problem that cannot be seen from anywhere but this machine.
 *
 * Asked for after "the code is asked for once, not twice, and the cases do not sync" — a
 * report whose answer was in the lawyer's own logs and nowhere else. They switch this on, do
 * what goes wrong, switch it off and send the one file it leaves.
 *
 * Says plainly what goes in and what never does, before the button and not after it: a
 * recording of what a lawyer did in their case files is not nothing, and they are the one
 * deciding to send it. It ends on its own after three days, so a recording forgotten does not
 * go on for ever.
 */
export function DiagnosticsSettings() {
  const [state, setState] = useState<DiagnosticsState | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [said, setSaid] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;

    void (async () => {
      try {
        const answer = await api.diagnostics.status();
        if (!cancelled) setState(answer);
      } catch (e) {
        if (!cancelled) setFailure(e instanceof Error ? e.message : "מצב ההקלטה לא נקרא.");
      }
    })();

    return () => {
      cancelled = true;
    };
  }, []);

  async function run(action: () => Promise<DiagnosticsState>, done: string) {
    setBusy(true);
    setFailure(null);
    try {
      setState(await action());
      setSaid(done);
    } catch (e) {
      setFailure(e instanceof Error ? e.message : "הפעולה נכשלה.");
    } finally {
      setBusy(false);
    }
  }

  async function open() {
    setFailure(null);
    try {
      await api.diagnostics.open();
      setSaid("הקובץ מסומן בחלון שנפתח. אפשר לגרור אותו להודעת דוא״ל.");
    } catch (e) {
      setFailure(e instanceof Error ? e.message : "התיקייה לא נפתחה.");
    }
  }

  const newest = state?.files[0] ?? null;

  return (
    <section className="card settings-section">
      <h2>יומן אבחון</h2>

      <p className="prose">
        כשמשהו לא עובד כמו שצריך — למשל חלון הקוד של הכרטיס מופיע רק פעם אחת, או שהתיקים אינם
        מסתנכרנים — אפשר להקליט יומן של מה שהתוכנה עושה ולשלוח אותו לתמיכה. מפעילים את ההקלטה,
        עושים שוב את מה שלא עבד, מפסיקים, ושולחים את הקובץ.
      </p>

      <details className="explain">
        <summary>מה נרשם ביומן, ומה לא</summary>
        <div className="field-help">
          <p>
            נרשמים: כל סנכרון ותוצאתו, מספרי התיקים, כל בקשה לקוד הכרטיס — מתי נפתח חלון הקוד,
            מתי נסגר, ואיזה חלק נפתח או נכשל ומדוע — מה ראה קורא הכרטיסים, הודעות שגיאה וקודי
            השגיאה של ווינדוס, וגרסת התוכנה ומערכת ההפעלה.
          </p>
          <p>
            <strong>לא נרשמים</strong>: תוכן של מסמכים, שמות צדדים, השם ומספר הזהות שבתעודה —
            ו<strong>קוד הכרטיס, שהתוכנה אינה יכולה לקרוא בכלל</strong>.
          </p>
          <p>
            היומן נשמר רק במחשב הזה, כקובץ טקסט שאפשר לפתוח ולקרוא לפני ששולחים. התוכנה אינה
            שולחת אותו לשום מקום. ההקלטה נמשכת גם אחרי סגירת התוכנה, ונעצרת מעצמה אחרי שלושה
            ימים.
          </p>
        </div>
      </details>

      {failure && (
        <p className="error-state" role="alert">
          {failure}
        </p>
      )}

      {state === null && !failure ? (
        <p>טוען…</p>
      ) : (
        state && (
          <>
            {state.recording ? (
              <p className="prose">
                <strong>מקליט עכשיו</strong>
                {state.startedAt && (
                  <>
                    {" · "}מאז <HDate value={state.startedAt} withTime />
                  </>
                )}
                {state.endsAt && (
                  <>
                    {" · "}ייעצר מעצמו ב־<HDate value={state.endsAt} withTime />
                  </>
                )}
              </p>
            ) : (
              <p className="prose">ההקלטה כבויה.</p>
            )}

            <div className="wizard-actions">
              {state.recording ? (
                <button
                  type="button"
                  className="btn-primary"
                  disabled={busy}
                  onClick={() =>
                    void run(api.diagnostics.stop, "ההקלטה הופסקה. הקובץ מוכן לשליחה.")
                  }
                >
                  הפסיקו את ההקלטה
                </button>
              ) : (
                <button
                  type="button"
                  className="btn-primary"
                  disabled={busy}
                  onClick={() =>
                    void run(
                      api.diagnostics.start,
                      "ההקלטה התחילה. עשו עכשיו את מה שלא עבד, וחזרו לכאן כדי להפסיק.",
                    )
                  }
                >
                  התחילו להקליט
                </button>
              )}

              {newest && (
                <button type="button" className="btn-secondary" onClick={() => void open()}>
                  הציגו את הקובץ בתיקייה
                </button>
              )}
            </div>

            {newest && (
              <p className="field-help">
                הקובץ האחרון: <bdi className="num is-path">{newest.path}</bdi>
                {" · "}
                <bdi className="num">{size(newest.bytes)}</bdi>
              </p>
            )}
          </>
        )
      )}

      {/* Polite: a confirmation must not interrupt (SC 2.2.4). */}
      <p role="status" aria-live="polite" className="save-status">
        {said}
      </p>
    </section>
  );
}
