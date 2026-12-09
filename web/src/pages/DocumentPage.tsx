import { useEffect, useRef, useState } from "react";
import { Link, useParams } from "react-router-dom";

import { CaseNo } from "../components/Num";
import { api } from "../lib/api";

type ViewState =
  | { kind: "checking" }
  | { kind: "local" }
  | { kind: "remote-idle" }
  | { kind: "remote-loading" }
  | { kind: "shown" }
  | { kind: "failed"; message: string };

/**
 * The document viewer.
 *
 * The naive version — point an iframe at the endpoint and hope — showed a blank white
 * rectangle for over a minute, because fetching a document from נט המשפט takes about 70
 * seconds and an empty iframe says nothing while it waits. Worse, it did that even for
 * documents already sitting on disk from a sync.
 *
 * So the viewer asks first whether the document is local. If it is, the iframe mounts
 * immediately and opens instantly. If it is not, nothing is mounted until the user asks
 * for it — with the cost stated up front rather than discovered by staring at white.
 */
export default function DocumentPage() {
  const { caseKey = "", documentId = "" } = useParams();
  const id = Number(documentId);
  const [state, setState] = useState<ViewState>({ kind: "checking" });
  const frame = useRef<HTMLIFrameElement>(null);

  useEffect(() => {
    if (!Number.isFinite(id)) return;
    let cancelled = false;

    api.documents
      .status(id)
      .then((s) => {
        if (cancelled) return;
        setState(s.local ? { kind: "local" } : { kind: "remote-idle" });
      })
      .catch(() => {
        if (cancelled) return;
        // If the check itself fails, offer the fetch rather than blocking the user.
        setState({ kind: "remote-idle" });
      });

    return () => {
      cancelled = true;
    };
  }, [id]);

  if (!Number.isFinite(id)) {
    return (
      <>
        <h1>מסמך</h1>
        <p className="error-state" role="alert">
          מזהה המסמך אינו תקין.
        </p>
      </>
    );
  }

  const url = api.documents.contentUrl(id);
  const caseDisplay = caseKey.replace(/-(\d{2})(\d{2})$/, "-$2");
  const showFrame = state.kind === "local" || state.kind === "remote-loading" || state.kind === "shown";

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
          <li aria-current="page">
            מסמך <bdi className="num">{id}</bdi>
          </li>
        </ol>
      </nav>

      <h1>
        מסמך <bdi className="num">{id}</bdi>
      </h1>

      <div className="doc-toolbar">
        <a className="btn-secondary" href={url} download>
          שמור עותק של מסמך <bdi className="num">{id}</bdi>
        </a>
        {state.kind === "local" && (
          <span className="doc-badge">מהעותק המקומי — נטען מיד</span>
        )}
      </div>

      {state.kind === "checking" && (
        <p className="loading-state" role="status">
          בודק אם המסמך כבר נמצא במחשב…
        </p>
      )}

      {state.kind === "remote-idle" && (
        <div className="card prose">
          <h2>המסמך אינו שמור במחשב</h2>
          <p>
            משיכת מסמך מנט המשפט אורכת כדקה. אפשר להוריד אותו עכשיו, או לסנכרן את התיק כולו
            פעם אחת ואז כל מסמכיו ייפתחו מיידית.
          </p>
          <div className="wizard-actions">
            <button
              type="button"
              className="btn-primary"
              onClick={() => setState({ kind: "remote-loading" })}
            >
              הצג את המסמך עכשיו
            </button>
            <Link className="btn-secondary" to={`/cases/${encodeURIComponent(caseKey)}`}>
              מעבר לסנכרון התיק
            </Link>
          </div>
        </div>
      )}

      {state.kind === "remote-loading" && (
        <p className="loading-state" role="status" aria-live="polite">
          מוריד את המסמך מנט המשפט. זה אורך כדקה — אפשר להמתין כאן.
        </p>
      )}

      {state.kind === "failed" && (
        <p className="error-state" role="alert">
          {state.message} אפשר לשמור את הקובץ ולפתוח אותו בתוכנה חיצונית.
        </p>
      )}

      {showFrame && (
        <iframe
          ref={frame}
          className="doc-frame"
          src={url}
          title={`תצוגת מסמך ${id}`}
          onLoad={() => setState({ kind: "shown" })}
          onError={() =>
            setState({ kind: "failed", message: "לא ניתן להציג את המסמך כאן." })
          }
        />
      )}

      <p className="prose text-muted">
        המסמך מוצג כפי שהתקבל מנט המשפט. אם הוא נסרק ולא הופק ממנו טקסט, ייתכן שקורא מסך לא
        יוכל להקריא אותו — זהו מאפיין של הקובץ המקורי ולא של התוכנה.
      </p>
    </>
  );
}
