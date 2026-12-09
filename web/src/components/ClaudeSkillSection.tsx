import { useEffect, useState } from "react";

import { api, type ClaudeSkillStatus } from "../lib/api";

/**
 * Working on a case with Claude: the skill this application carries, and the button that
 * installs it.
 *
 * Installed only on a press, into the folder Claude reads skills from. After that the
 * application keeps it current by itself — an update that changed the skill replaces it, one
 * that did not leaves the files alone — and a folder of that name it did not write is never
 * touched. Nothing here reaches a network.
 */
export function ClaudeSkillSection() {
  const [status, setStatus] = useState<ClaudeSkillStatus | null>(null);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    api.claudeSkill
      .status()
      .then(setStatus)
      .catch(() => setStatus(null));
  }, []);

  async function run(action: "install" | "remove") {
    setBusy(true);
    setMessage(null);
    setFailed(false);
    try {
      const next = await (action === "install" ? api.claudeSkill.install() : api.claudeSkill.remove());
      setStatus(next);
      setMessage(action === "install" ? "הסקיל הותקן. פתחו שיחה חדשה ב־Claude כדי שיזהה אותו." : "הסקיל הוסר.");
    } catch (e) {
      setFailed(true);
      setMessage(e instanceof Error ? e.message : "הפעולה נכשלה.");
    } finally {
      setBusy(false);
    }
  }

  const state = status?.state;

  return (
    <section className="card settings-section">
      <h2>עבודה על תיקים עם Claude</h2>

      <p className="prose">
        לכל תיק שיש לו מסמכים במחשב נשמר קובץ מידע גלוי, <bdi>תיק.md</bdi>, עם כל פריט, התאריך, המקור
        והקובץ שלו. הסקיל <bdi>{status?.name ?? "ahabal-case"}</bdi> מלמד את Claude למצוא את התיק, לקרוא
        קודם את הקובץ הזה, ולפתוח רק את המסמכים שהשאלה צריכה. הוא קורא בלבד: אינו פונה לנט המשפט ואינו
        משנה דבר.
      </p>

      <p className="prose">
        {state === "upToDate" && <>הסקיל מותקן ומעודכן, ב־<bdi>{status!.path}</bdi>. הוא יתעדכן לבד עם התוכנה.</>}
        {state === "outdated" && <>מותקנת גרסה קודמת של הסקיל. היא תתעדכן בפתיחה הבאה של התוכנה, או עכשיו בלחיצה.</>}
        {state === "notInstalled" && <>הסקיל אינו מותקן.</>}
        {state === "notOurs" && (
          <>
            בתיקייה <bdi>{status!.path}</bdi> יש כבר סקיל באותו שם שלא הותקן מאהבל המשפט. הוא לא יוחלף —
            העבירו אותו למקום אחר כדי להתקין את זה.
          </>
        )}
        {status === null && <>לא ניתן היה לבדוק אם הסקיל מותקן.</>}
      </p>

      <p className="text-muted prose">
        מסמכי בית משפט הם חומר חסוי. כשמבקשים מ־Claude לעבוד על תיק, המסמכים שהוא קורא נשלחים לשירות
        של Anthropic כחלק מהשיחה.
      </p>

      <div className="wizard-actions">
        {(state === "notInstalled" || state === "outdated") && (
          <button type="button" className="btn-primary" disabled={busy} onClick={() => run("install")}>
            {busy ? "מתקין…" : state === "outdated" ? "עדכנו את הסקיל עכשיו" : "התקינו את הסקיל ב־Claude"}
          </button>
        )}
        {(state === "upToDate" || state === "outdated") && (
          <button type="button" className="btn-secondary" disabled={busy} onClick={() => run("remove")}>
            הסירו את הסקיל
          </button>
        )}
      </div>

      <p role="status" aria-live="polite" className={failed ? "error-state" : "save-status"}>
        {message}
      </p>
    </section>
  );
}
