import { useCallback, useEffect, useRef, useState } from "react";
import { Link, useLocation, useParams } from "react-router-dom";

import { CaseNo, HDate } from "../components/Num";
import { useTabTitle } from "../components/OpenTabs";
import { api, type SyncJob, type WatchedDecision } from "../lib/api";
import { RetryNote } from "../components/RetryNote";

type Phase =
  | { kind: "checking" }
  | { kind: "none" }
  | { kind: "absent"; lastError: string | null; retrying: boolean }
  | { kind: "fetching"; job: SyncJob | null }
  | { kind: "ready"; decision: WatchedDecision }
  | { kind: "failed"; message: string };

/**
 * One published decision, shown inside the application.
 *
 * The watched-case counterpart of PortalDocumentPage, and it exists because the list used to
 * open the file with `target="_blank"` — which the main window refuses, like every new
 * window. The link did nothing at all, and from the chair that reads as a decision that will
 * not open. A published decision is now shown the way the lawyer's own documents are: on its
 * own screen, in a frame, with a copy to save.
 *
 * The fetch is a job and this screen follows it. It re-runs the public search and clicks the
 * row, which takes a minute or two in a case with hundreds of decisions, so a button that
 * returns at once cannot be all there is to see.
 */
export default function WatchedDocumentPage() {
  const { storageKey = "", decisionId = "" } = useParams();
  const location = useLocation();
  const startOnArrival = (location.state as { start?: boolean } | null)?.start === true;

  const [phase, setPhase] = useState<Phase>({ kind: "checking" });
  const [caseDisplay, setCaseDisplay] = useState<string | null>(null);
  const [title, setTitle] = useState<string | null>(null);
  useTabTitle(title);
  const poll = useRef<number | null>(null);
  const started = useRef(false);

  const stopPolling = useCallback(() => {
    if (poll.current !== null) {
      clearInterval(poll.current);
      poll.current = null;
    }
  }, []);

  /** Reads what this machine holds for the decision, and says what that means. */
  const load = useCallback(
    async (failure?: string): Promise<WatchedDecision | null> => {
      try {
        const held = await api.watched.decisions(storageKey);
        setCaseDisplay(held.display);

        const decision = held.decisions.find((d) => d.id === decisionId) ?? null;

        if (!decision) {
          setPhase({ kind: "failed", message: "ההחלטה אינה מופיעה עוד ברשימה השמורה של התיק." });
          return null;
        }

        setTitle(titleOf(decision));

        if (decision.document) setPhase({ kind: "ready", decision });
        else if (!decision.hasDocument) setPhase({ kind: "none" });
        else if (failure) setPhase({ kind: "failed", message: failure });
        else setPhase({ kind: "absent", lastError: decision.problem, retrying: decision.retrying === true });

        return decision;
      } catch (e: unknown) {
        setPhase({
          kind: "failed",
          message: e instanceof Error ? e.message : "לא ניתן לקרוא את ההחלטה.",
        });
        return null;
      }
    },
    [storageKey, decisionId],
  );

  /** Follows a running fetch, and reads the decision again when it ends. */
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

          // The job's own reason, not the stored one: the stored problem is from whatever
          // attempt came before this one.
          const failure =
            job.status === "done"
              ? undefined
              : job.status === "cancelled"
                ? "ההורדה בוטלה."
                : (job.error ?? "הורדת המסמך נכשלה.");

          await load(failure);
        } catch {
          /* transient; the next tick retries */
        }
      }, 1500);
    },
    [load, stopPolling],
  );

  const startFetch = useCallback(async () => {
    setPhase({ kind: "fetching", job: null });

    try {
      // Joins a fetch already running for this decision rather than queueing a second one.
      const job = await api.watched.fetchDocument(storageKey, decisionId);
      watch(job.id);
    } catch (e: unknown) {
      setPhase({
        kind: "failed",
        message: e instanceof Error ? e.message : "לא ניתן להתחיל את ההורדה.",
      });
    }
  }, [storageKey, decisionId, watch]);

  useEffect(() => {
    let cancelled = false;

    void load().then((decision) => {
      if (cancelled || started.current) return;

      // Arrived from the decision's own button: that press was the request. Arrived any other
      // way — a reload, a notification — the screen asks first, as the lawyer's own
      // documents do.
      if (decision && decision.hasDocument && !decision.document && startOnArrival) {
        started.current = true;
        void startFetch();
      }
    });

    return () => {
      cancelled = true;
      stopPolling();
    };
  }, [load, startFetch, startOnArrival, stopPolling]);

  const caseLink = `/watched/${encodeURIComponent(storageKey)}`;
  const url = api.watched.documentUrl(storageKey, decisionId);

  return (
    <>
      <nav aria-label="מיקום" className="breadcrumbs">
        <ol>
          <li>
            <Link to="/watched">תיקים במעקב</Link>
          </li>
          <li>
            <Link to={caseLink}>
              תיק <CaseNo value={caseDisplay ?? storageKey} />
            </Link>
          </li>
          <li aria-current="page">{title ?? "החלטה"}</li>
        </ol>
      </nav>

      <h1>{title ?? "החלטה שפורסמה"}</h1>
      <p className="prose text-muted">
        מהאתר הציבורי · תיק <CaseNo value={caseDisplay ?? storageKey} />
      </p>

      {phase.kind === "checking" && (
        <p className="loading-state" role="status">
          בודק אם ההחלטה כבר נמצאת במחשב…
        </p>
      )}

      {phase.kind === "none" && (
        <p className="prose" role="status">
          באתר הציבורי לא צורף מסמך להחלטה הזו.
        </p>
      )}

      {phase.kind === "absent" && (
        <div className="card prose">
          <h2>ההחלטה אינה שמורה במחשב</h2>

          {/* Shown before the button, not after a second failure. */}
          {phase.lastError && (
            <p className="notice" role="status">
              הניסיון הקודם נכשל: {phase.lastError}
              {phase.retrying && <RetryNote />}
            </p>
          )}

          <p>
            האתר הציבורי אינו מוסר את ההחלטה כקובץ. התוכנה מחפשת שוב את התיק, פותחת את ההחלטה
            במציג של האתר ומרכיבה מתמונות העמודים קובץ PDF — בלי כרטיס ובלי קוד. בתיק עם מאות
            החלטות זה אורך דקה או שתיים, והפנייה נרשמת ביומן הפניות לאתר הציבורי.
          </p>
          <div className="wizard-actions">
            <button type="button" className="btn-primary" onClick={() => void startFetch()}>
              הורידו את ההחלטה מהאתר הציבורי
            </button>
            <Link className="btn-secondary" to={caseLink}>
              חזרה לתיק
            </Link>
          </div>
        </div>
      )}

      {phase.kind === "fetching" && (
        <div className="card">
          <p className="loading-state" role="status" aria-live="polite">
            {phase.job?.stage ?? "פותח את ההחלטה באתר הציבורי"}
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
              aria-label="התקדמות הורדת ההחלטה"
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
            <button type="button" className="btn-secondary" onClick={() => void startFetch()}>
              נסו שוב
            </button>
            <Link className="btn-secondary" to={caseLink}>
              חזרה לתיק
            </Link>
          </div>
        </div>
      )}

      {phase.kind === "ready" && phase.decision.document && (
        <>
          <div className="doc-toolbar">
            <a className="btn-secondary" href={url} download={phase.decision.document.fileName}>
              שמרו עותק של {title ?? "ההחלטה"}
            </a>
            <span className="doc-badge">
              מהעותק המקומי · <bdi className="num">{phase.decision.document.pages}</bdi> עמודים ·{" "}
              <HDate value={phase.decision.document.downloadedAt} withTime />
            </span>
          </div>

          <iframe className="doc-frame" src={url} title={`תצוגת ${title ?? "ההחלטה"}`} />

          <p className="prose text-muted">
            ההחלטה הורכבה מתמונות העמודים שהאתר הציבורי מציג, ולכן <strong>אין בה שכבת טקסט</strong>
            {" "}— אי אפשר לחפש בה, להעתיק ממנה או להקריא אותה בקורא מסך. זהו אופן ההגשה של
            המציג באתר ולא מגבלה של התוכנה.
          </p>
        </>
      )}
    </>
  );
}

/** What to call the decision, out of the site's own columns — the same words the list shows. */
function titleOf(decision: WatchedDecision): string | null {
  const date = decision.fields.DecisionSignatureDate?.trim().split(" ")[0];
  const kind = decision.fields.DecisionTypeName?.trim();

  if (date && kind) return `${kind} מיום ${date}`;
  return kind || null;
}
