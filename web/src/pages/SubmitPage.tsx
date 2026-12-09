import { useEffect, useId, useRef, useState } from "react";
import { Link } from "react-router-dom";

import { LoadingState } from "../components/Feedback";
import { FileDropZone } from "../components/FileDropZone";
import { CaseNo } from "../components/Num";
import { useApi } from "../hooks/useApi";
import { api, type DraftFile, type SubmissionDraft, type TrackedCase } from "../lib/api";

/**
 * Preparing a filing. One screen.
 *
 * It was a four-step wizard. A wizard is the right shape when later steps depend on
 * earlier answers, and here they do not — a filing is a case, some files, and a few
 * optional details. Splitting that across four screens hid how little was actually being
 * asked, and made reviewing the whole thing impossible until the end. Everything required
 * is now visible at once, and the optional fields sit behind a disclosure so the common
 * case is short without the rest being unreachable.
 *
 * Two things did not change, because they are not about convenience:
 *
 * A filing to a court cannot be undone. So the confirm step is still deliberate — a full
 * restatement, an explicit checkbox, and no focus on the button that acts. That is SC
 * 3.3.6 Error Prevention (All), which applies to legal commitments by name.
 *
 * And CaseSubmissionSI is still locked, so nothing can be transmitted today. Rather than
 * failing at the end, the screen finishes the job the only way currently available: it
 * exports a package to hand to the official portal. The work is never wasted, and if
 * signing is solved the same draft transmits with nothing re-entered.
 */
export default function SubmitPage() {
  const { state: casesState } = useApi(() => api.cases.list(), []);

  const [draft, setDraft] = useState<SubmissionDraft>(() => ({
    id: crypto.randomUUID(),
    caseStorageKey: null,
    caseDisplay: null,
    submissionTaskId: null,
    documentTypeName: null,
    party: null,
    description: null,
    files: [],
    createdAt: new Date().toISOString(),
    updatedAt: new Date().toISOString(),
    completedAs: null,
    completedAt: null,
  }));

  const [confirmed, setConfirmed] = useState(false);
  const [uploading, setUploading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<{ directory: string; files: string[] } | null>(null);
  const [working, setWorking] = useState(false);

  const caseFieldId = useId();
  const typeFieldId = useId();
  const partyFieldId = useId();
  const descriptionFieldId = useId();
  const taskFieldId = useId();
  const confirmId = useId();
  const heading = useRef<HTMLHeadingElement>(null);

  // Autosave. A draft has to survive a crash, a closed window, or a day's interruption —
  // SC 2.2.6 asks for at least twenty hours, and these are simply permanent.
  useEffect(() => {
    const timer = setTimeout(() => {
      void api.submissions.save(draft).catch(() => {
        /* best effort; the draft stays in memory regardless */
      });
    }, 400);
    return () => clearTimeout(timer);
  }, [draft]);

  useEffect(() => {
    if (result) heading.current?.focus();
  }, [result]);

  function update(patch: Partial<SubmissionDraft>) {
    setDraft((current) => ({ ...current, ...patch, updatedAt: new Date().toISOString() }));
  }

  async function addFiles(list: FileList) {
    setError(null);
    setUploading(true);
    try {
      const files = await api.submissions.addFiles(draft.id, list);
      update({ files });
    } catch (e) {
      setError(e instanceof Error ? e.message : "לא ניתן היה לצרף את הקבצים.");
    } finally {
      setUploading(false);
    }
  }

  async function removeFile(fileId: string) {
    try {
      update({ files: await api.submissions.removeFile(draft.id, fileId) });
    } catch (e) {
      setError(e instanceof Error ? e.message : "לא ניתן היה להסיר את הקובץ.");
    }
  }

  async function exportPackage() {
    setError(null);
    setWorking(true);
    try {
      setResult(await api.submissions.buildPackage(draft.id));
    } catch (e) {
      setError(e instanceof Error ? e.message : "ייצוא חבילת ההגשה נכשל.");
    } finally {
      setWorking(false);
    }
  }

  if (result) return <Receipt draft={draft} result={result} headingRef={heading} />;

  const cases: TrackedCase[] = casesState.status === "ready" ? casesState.data : [];
  const ready = !!draft.caseStorageKey && draft.files.length > 0;

  return (
    <>
      <h1 ref={heading} tabIndex={-1}>
        הגשת מסמך
      </h1>

      <p className="prose">
        בחרו תיק, צרפו קבצים, ואשרו. הטיוטה נשמרת אוטומטית בכל שינוי — אפשר לעזוב ולחזור.
      </p>

      {casesState.status === "loading" && <LoadingState>טוען את רשימת התיקים…</LoadingState>}

      <form className="card submit-form" onSubmit={(e) => e.preventDefault()} noValidate>
        <div className="field">
          <label htmlFor={caseFieldId}>
            תיק <span className="required-mark" aria-hidden="true">*</span>
            <span className="sr-only">(שדה חובה)</span>
          </label>
          <select
            id={caseFieldId}
            value={draft.caseStorageKey ?? ""}
            onChange={(e) => {
              const selected = cases.find((c) => c.storageKey === e.target.value);
              update({
                caseStorageKey: selected?.storageKey ?? null,
                caseDisplay: selected?.display ?? null,
              });
            }}
          >
            <option value="">— בחרו תיק —</option>
            {cases.map((tracked) => (
              <option key={tracked.storageKey} value={tracked.storageKey}>
                {tracked.nickname ? `${tracked.nickname} — ${tracked.display}` : tracked.display}
              </option>
            ))}
          </select>
          <p className="field-help">
            רק תיקים שהוספתם למעקב.{" "}
            <Link to="/">הוספת תיק</Link>
          </p>
        </div>

        <FileDropZone
          files={draft.files}
          busy={uploading}
          onAdd={(list) => void addFiles(list)}
          onRemove={(id) => void removeFile(id)}
        />

        {/* Optional fields, folded away. Keeping them on the page but out of the way is
            what lets the required part stay short without anything becoming unreachable. */}
        <details className="optional-fields">
          <summary>פרטים נוספים (רשות)</summary>

          <div className="field">
            <label htmlFor={typeFieldId}>סוג המסמך</label>
            <input
              id={typeFieldId}
              value={draft.documentTypeName ?? ""}
              onChange={(e) => update({ documentTypeName: e.target.value || null })}
              autoComplete="off"
            />
            <p className="field-help">
              טבלאות הקוד של נט המשפט חסומות, ולכן זהו שדה חופשי ולא רשימה.
            </p>
          </div>

          <div className="field">
            <label htmlFor={partyFieldId}>הצד המגיש</label>
            <input
              id={partyFieldId}
              value={draft.party ?? ""}
              onChange={(e) => update({ party: e.target.value || null })}
              autoComplete="off"
            />
          </div>

          <div className="field">
            <label htmlFor={descriptionFieldId}>תיאור</label>
            <textarea
              id={descriptionFieldId}
              rows={3}
              value={draft.description ?? ""}
              onChange={(e) => update({ description: e.target.value || null })}
            />
          </div>

          <div className="field">
            <label htmlFor={taskFieldId}>מספר משימת הגשה</label>
            <input
              id={taskFieldId}
              value={draft.submissionTaskId ?? ""}
              onChange={(e) => update({ submissionTaskId: e.target.value || null })}
              autoComplete="off"
              inputMode="numeric"
              dir="ltr"
            />
            <p className="field-help">
              אם ידוע לכם. הרשימה עצמה מגיעה משירות חסום, ולכן אינה נטענת אוטומטית.
            </p>
          </div>
        </details>

        {error && (
          <p className="error-state" role="alert">
            {error}
          </p>
        )}

        {/* The restatement. A filing cannot be undone, so nothing is committed before the
            whole of it has been shown back in plain language (SC 3.3.6). */}
        <section className="submit-review" aria-labelledby="review-heading">
          <h2 id="review-heading">לפני האישור</h2>

          {!ready ? (
            <p className="text-muted">
              יש לבחור תיק ולצרף לפחות קובץ אחד.
            </p>
          ) : (
            <dl className="review">
              <dt>תיק</dt>
              <dd>
                <CaseNo value={draft.caseDisplay ?? ""} />
              </dd>
              <dt>קבצים</dt>
              <dd>
                <bdi className="num">{draft.files.length}</bdi> —{" "}
                {draft.files.map((f) => f.originalName).join(", ")}
              </dd>
              {draft.documentTypeName && (
                <>
                  <dt>סוג המסמך</dt>
                  <dd>{draft.documentTypeName}</dd>
                </>
              )}
              {draft.party && (
                <>
                  <dt>הצד המגיש</dt>
                  <dd>{draft.party}</dd>
                </>
              )}
              {draft.description && (
                <>
                  <dt>תיאור</dt>
                  <dd>{draft.description}</dd>
                </>
              )}
            </dl>
          )}

          <div className="field">
            <label className="checkbox-row" htmlFor={confirmId}>
              <input
                id={confirmId}
                type="checkbox"
                checked={confirmed}
                disabled={!ready}
                onChange={(e) => setConfirmed(e.target.checked)}
              />
              <span>בדקתי את הפרטים ואת הקבצים, ואני מאשר/ת את ההגשה.</span>
            </label>
          </div>

          <p className="notice notice-source prose">
            שירות ההגשה של נט המשפט חסום כרגע, ולכן ההגשה אינה נשלחת מכאן. התוכנה תייצר
            חבילת הגשה מוכנה — הקבצים, דף נתונים ורשימת בדיקה — שתוכלו להעלות לפורטל הרשמי.
          </p>

          <div className="wizard-actions">
            <button
              type="button"
              className="btn-primary"
              disabled={!ready || !confirmed || working}
              onClick={() => void exportPackage()}
            >
              {working ? "מייצר חבילה…" : "צור חבילת הגשה"}
            </button>
          </div>
        </section>
      </form>
    </>
  );
}

function Receipt({
  draft,
  result,
  headingRef,
}: {
  draft: SubmissionDraft;
  result: { directory: string; files: string[] };
  headingRef: React.RefObject<HTMLHeadingElement | null>;
}) {
  return (
    <>
      <h1 ref={headingRef} tabIndex={-1}>
        חבילת ההגשה מוכנה
      </h1>

      <div className="card prose">
        <dl className="review">
          <dt>תיק</dt>
          <dd>
            <CaseNo value={draft.caseDisplay ?? ""} />
          </dd>
          <dt>תיקייה</dt>
          <dd>
            <bdi>{result.directory}</bdi>
          </dd>
        </dl>

        <h2>מה נוצר</h2>
        <ul>
          {result.files.map((file) => (
            <li key={file}>
              <bdi>{file}</bdi>
            </li>
          ))}
        </ul>

        <p>
          העלו את הקבצים באתר נט המשפט. דף הנתונים מכיל את כל מה שהזנתם, כדי
          שלא תצטרכו להקליד אותו שוב.
        </p>

        <div className="wizard-actions">
          <Link className="btn-secondary" to="/submit" reloadDocument>
            הגשה נוספת
          </Link>
        </div>
      </div>
    </>
  );
}

export type { DraftFile };
