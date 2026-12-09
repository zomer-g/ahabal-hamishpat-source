import { useEffect, useState } from "react";

import { HDate } from "./Num";
import { api, type PublicAccessEntry } from "../lib/api";

/**
 * Every anonymous look this machine has taken at the public site.
 *
 * The half of the obligation that survives nobody watching the screen. This application
 * reaches נט המשפט when it is asked to; watching a public case is the second thing that goes
 * out on a timer, at moments chosen by the clock rather than by a person. The status strip
 * says so while it happens — which covers somebody who is looking, and a watch runs precisely
 * when nobody is.
 *
 * So there is a file, and this is it on screen. Nothing is summarised away: a check that
 * failed, a check that found nothing, and a check that brought back five decisions are three
 * separate lines. Plain text on disk and not DPAPI, for the same reason the update log is —
 * a record you cannot open without the program that wrote it is a record you have to take on
 * trust, which is not a record.
 *
 * It carries case numbers and nothing else: no name, no party, no content. The watch list
 * itself is encrypted; this is the audit trail, and an audit trail that leaked the substance
 * of what was watched would be a worse problem than the one it solves.
 */
export function PublicAccessSettings() {
  const [log, setLog] = useState<PublicAccessEntry[] | null>(null);
  const [file, setFile] = useState<string | null>(null);
  const [failed, setFailed] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;

    void (async () => {
      try {
        const answer = await api.watched.log(100);
        if (cancelled) return;
        setLog(answer.entries);
        setFile(answer.file);
      } catch (e) {
        if (!cancelled) setFailed(e instanceof Error ? e.message : "היומן לא נקרא.");
      }
    })();

    return () => {
      cancelled = true;
    };
  }, []);

  return (
    <details className="manage-cases">
      <summary>פניות לאתר הציבורי — היומן המלא</summary>

      <div className="card">
        <p className="prose">
          כל בדיקה של תיק במעקב נרשמת כאן, גם כשאיש אינו צופה במסך. הבדיקות נעשות{" "}
          <strong>בלי תעודה ובלי הזדהות</strong>, ולכן אינן מיוחסות לכם באתר. היומן נושא
          מספרי תיקים בלבד — לא שם, לא צד ולא תוכן.
        </p>

        <p className="prose text-muted">
          הקובץ: {file && <bdi className="num is-path">{file}</bdi>}
        </p>

        {failed && (
          <p className="error-state" role="alert">
            {failed}
          </p>
        )}

        {log === null && !failed ? (
          <p>טוען…</p>
        ) : log !== null && log.length === 0 ? (
          // Never "nothing happened". An empty log is a real and meaningful answer: this
          // machine has not contacted the public site at all.
          <p>התוכנה מעולם לא פנתה לאתר הציבורי מהמחשב הזה.</p>
        ) : (
          log !== null && (
            <div className="table-scroll">
              <table>
                <caption className="sr-only">
                  פניות לאתר הציבורי, מהאחרונה לראשונה
                </caption>
                <thead>
                  <tr>
                    <th scope="col">מתי</th>
                    <th scope="col">תיק</th>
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
                        <bdi className="num">{entry.caseNumber}</bdi>
                      </td>
                      <td>
                        {entry.outcome}
                        {/* Said only when something came back. "0 החלטות" beside a failure
                            would read as "the case is empty", which is the one thing a
                            failed look must never be able to say. */}
                        {entry.decisions > 0 && (
                          <>
                            {" · "}
                            <bdi className="num">{entry.decisions}</bdi> החלטות
                          </>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )
        )}
      </div>
    </details>
  );
}
