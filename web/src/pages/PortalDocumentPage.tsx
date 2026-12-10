import { useCallback, useEffect, useRef, useState } from "react";
import { Link, useParams, useSearchParams } from "react-router-dom";

import { CaseNo } from "../components/Num";
import { useTabTitle } from "../components/OpenTabs";
import { useAuthMode } from "../hooks/useAuthMode";
import { api, type PortalDocumentStatus, type PortalFolder, type SyncJob } from "../lib/api";

type Phase =
  | { kind: "checking" }
  | { kind: "absent"; lastError: string | null }
  | { kind: "fetching"; job: SyncJob | null }
  | { kind: "ready"; status: PortalDocumentStatus }
  | { kind: "failed"; message: string };

/**
 * A document from one of the portal's folder screens.
 *
 * נט המשפט does not serve these as files. Its viewer renders each page to a PNG and hands
 * them over a few at a time, so the document is fetched as pictures and assembled into a
 * PDF on the way to disk. What that costs the reader is stated on the page rather than
 * left to be discovered: there is no text layer, so the result cannot be searched, copied
 * from, or read aloud by a screen reader. Where DocumentSI works it returns the real PDF
 * and stays the better source — this is for what the API refuses.
 *
 * The fetch is never automatic. It runs a full navigation through the portal, which
 * rate-limits, and saving privileged material to a machine is the lawyer's decision.
 */
/** What נט המשפט's folder tree calls each screen a document can come from. */
const FOLDER_LABELS: Record<PortalFolder, string> = {
  Pleas: "כתבי טענות",
  Motions: "בקשות והחלטות",
  Protocols: "פרוטוקולים",
  Decisions: "החלטות בתיק",
  Verdicts: "פסקי דין",
};

export default function PortalDocumentPage() {
  const { caseKey = "" } = useParams();
  const [params] = useSearchParams();
  const mode = useAuthMode();

  const key = params.get("key") ?? "";
  const folder = (params.get("folder") ?? "Pleas") as PortalFolder;
  const title = params.get("title");
  // An attachment opens through its own control; a document through the document button.
  // The server checks either against what the case's screen offered, not against this.
  const target = params.get("target") ?? "_ctl0:btnDocument";

  const [phase, setPhase] = useState<Phase>({ kind: "checking" });
  const poll = useRef<number | null>(null);

  const caseDisplay = caseKey.replace(/-(\d{2})(\d{2})$/, "-$2");
  const folderLabel = FOLDER_LABELS[folder] ?? "בקשות והחלטות";
  useTabTitle(title);

  const stopPolling = useCallback(() => {
    if (poll.current !== null) {
      clearInterval(poll.current);
      poll.current = null;
    }
  }, []);

  /** Watches a running fetch and reloads the status when it ends. */
  const watch = useCallback(
    (jobId: string) => {
      stopPolling();
      poll.current = window.setInterval(async () => {
        try {
          const job = await api.jobs.get(jobId);
          if (job.status === "running") {
            setPhase({ kind: "fetching", job });
            return;
          }

          stopPolling();

          if (job.status === "done") {
            const status = await api.portal.documents.status(caseKey, key);
            setPhase(
              status?.local
                ? { kind: "ready", status }
                : { kind: "failed", message: "המסמך הורד אך לא נמצא בארכיון." },
            );
            return;
          }

          setPhase({
            kind: "failed",
            message:
              job.status === "cancelled"
                ? "ההורדה בוטלה."
                : (job.error ?? "הורדת המסמך נכשלה."),
          });
        } catch {
          /* transient; the next tick retries */
        }
      }, 1500);
    },
    [caseKey, key, stopPolling],
  );

  useEffect(() => {
    if (!key) return;
    let cancelled = false;

    api.portal.documents
      .status(caseKey, key)
      .then((status) => {
        if (cancelled) return;

        // A response that arrived but carries nothing is a broken answer, not a document
        // that is absent — and it must not read as one.
        if (!status) {
          setPhase({ kind: "failed", message: "לא התקבלה תשובה על מצב המסמך." });
          return;
        }

        if (status.local) {
          setPhase({ kind: "ready", status });
          return;
        }

        // A fetch may already be running from an earlier visit; join it rather than
        // queueing a second one behind the same card.
        if (status.activeJobId) {
          setPhase({ kind: "fetching", job: null });
          watch(status.activeJobId);
          return;
        }

        setPhase({ kind: "absent", lastError: status.lastError });
      })
      .catch((e: unknown) =>
        setPhase({
          kind: "failed",
          message: e instanceof Error ? e.message : "לא ניתן לבדוק את מצב המסמך.",
        }),
      );

    return () => {
      cancelled = true;
      stopPolling();
    };
  }, [caseKey, key, watch, stopPolling]);

  useEffect(() => stopPolling, [stopPolling]);

  async function startFetch() {
    setPhase({ kind: "fetching", job: null });
    try {
      const job = await api.portal.documents.fetch(caseKey, {
        key,
        folder,
        target,
        argument: key,
        title,
      });
      watch(job.id);
    } catch (e: unknown) {
      setPhase({
        kind: "failed",
        message: e instanceof Error ? e.message : "לא ניתן להתחיל את ההורדה.",
      });
    }
  }

  if (!key) {
    return (
      <>
        <h1>מסמך</h1>
        <p className="error-state" role="alert">
          לא צוין איזה מסמך להציג.
        </p>
      </>
    );
  }

  const url = api.portal.documents.contentUrl(caseKey, key);

  return (
    <>
      <nav aria-label="מיקום" className="breadcrumbs">
        <ol>
          <li>
            <Link to="/">התיקים שלי</Link>
          </li>
          <li>
            <Link to={`/cases/${encodeURIComponent(caseKey)}`}>
              תיק <CaseNo value={caseDisplay} />
            </Link>
          </li>
          <li aria-current="page">{title || "מסמך"}</li>
        </ol>
      </nav>

      <h1>{title || "מסמך מאתר נט המשפט"}</h1>
      <p className="prose text-muted">
        {folderLabel} · תיק <CaseNo value={caseDisplay} />
      </p>

      {phase.kind === "checking" && (
        <p className="loading-state" role="status">
          בודק אם המסמך כבר נמצא במחשב…
        </p>
      )}

      {phase.kind === "absent" && (
        <div className="card prose">
          <h2>המסמך אינו שמור במחשב</h2>

          {/* Shown before the button, not after a second failure. */}
          {phase.lastError && (
            <p className="notice" role="status">
              הניסיון הקודם נכשל: {phase.lastError}
            </p>
          )}

          <p>
            נט המשפט אינו מוסר את המסמך כקובץ. המציג שלו מרנדר כל עמוד לתמונה, והתוכנה
            מושכת את התמונות ומרכיבה מהן קובץ PDF. זה אורך דקה או שתיים,{" "}
            {mode === "nationalId"
              ? "ודורש כניסה בתוקף בהזדהות לאומית."
              : "ויכול לבקש את קוד הכרטיס."}
          </p>
          <div className="wizard-actions">
            <button type="button" className="btn-primary" onClick={startFetch}>
              הורד את המסמך מנט המשפט
            </button>
            <Link className="btn-secondary" to={`/cases/${encodeURIComponent(caseKey)}`}>
              חזרה לתיק
            </Link>
          </div>
        </div>
      )}

      {phase.kind === "fetching" && (
        <div className="card">
          <p className="loading-state" role="status" aria-live="polite">
            {phase.job?.stage ?? "פותח את המסמך בנט המשפט"}
            {phase.job && phase.job.total > 0 && (
              <>
                {" — "}
                <bdi className="num">{phase.job.completed}</bdi> מתוך{" "}
                <bdi className="num">{phase.job.total}</bdi> עמודים
              </>
            )}
          </p>
          {phase.job && phase.job.total > 0 && (
            <progress
              value={phase.job.completed}
              max={phase.job.total}
              aria-label="התקדמות הורדת המסמך"
            />
          )}
        </div>
      )}

      {phase.kind === "failed" && (
        <div className="card">
          <p className="error-state" role="alert">
            {phase.message}
          </p>
          <div className="wizard-actions">
            <button type="button" className="btn-secondary" onClick={startFetch}>
              נסה שוב
            </button>
          </div>
        </div>
      )}

      {phase.kind === "ready" && (
        <>
          <div className="doc-toolbar">
            <a className="btn-secondary" href={url} download={phase.status.fileName ?? undefined}>
              שמור עותק של {title || "המסמך"}
            </a>
            <span className="doc-badge">
              מהעותק המקומי · <bdi className="num">{phase.status.pages}</bdi> עמודים
            </span>
          </div>

          <iframe className="doc-frame" src={url} title={`תצוגת ${title || "מסמך"}`} />

          <p className="prose text-muted">
            המסמך הורכב מתמונות העמודים שנט המשפט מציג, ולכן <strong>אין בו שכבת טקסט</strong>
            {" "}— אי אפשר לחפש בו, להעתיק ממנו, או להקריא אותו בקורא מסך. זהו אופן ההגשה של
            המציג בנט המשפט ולא מגבלה של התוכנה.
          </p>
        </>
      )}
    </>
  );
}
