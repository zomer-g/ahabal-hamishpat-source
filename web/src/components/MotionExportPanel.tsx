import { useEffect, useState } from "react";
import { Link } from "react-router-dom";

import { api } from "../lib/api";

type State =
  | { kind: "loading" }
  | { kind: "ready"; text: string }
  | { kind: "failed"; message: string };

/**
 * The case, exported into the shape a motion is drafted from.
 *
 * It is a starting point rather than a document. Everything filled in comes from a single
 * source that stated it plainly — the court and case type from נט המשפט's case list, the
 * judge and hearing from the sittings it returned, the background from the case's own
 * process entities in their own words. Everything the application would have had to infer
 * is left blank, and the export says so at the top: which side is the client is the clear
 * example, because a case name gives both parties and a lawyer can appear for either.
 */
export function MotionExportPanel({ caseKey }: { caseKey: string }) {
  const [state, setState] = useState<State>({ kind: "loading" });
  const [copied, setCopied] = useState(false);

  useEffect(() => {
    let cancelled = false;

    api.cases
      .exportMotion(caseKey)
      .then((text) => {
        if (!cancelled) setState({ kind: "ready", text });
      })
      .catch((e: unknown) => {
        if (cancelled) return;
        setState({
          kind: "failed",
          message: e instanceof Error ? e.message : "לא ניתן היה להפיק את הייצוא.",
        });
      });

    return () => {
      cancelled = true;
    };
  }, [caseKey]);

  async function copy() {
    if (state.kind !== "ready") return;
    try {
      await navigator.clipboard.writeText(state.text);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 4000);
    } catch {
      // Clipboard access can be refused. The textarea below is selectable either way, so
      // there is always a way to get the text out.
      setCopied(false);
    }
  }

  if (state.kind === "loading") {
    return <p className="loading-state" role="status">מכין את הייצוא…</p>;
  }

  if (state.kind === "failed") {
    return <p className="error-state" role="alert">{state.message}</p>;
  }

  const file = `${caseKey}-בקשה.txt`;

  return (
    <>
      <p className="prose">
        פרטי התיק כפי שנאספו, בתבנית שממנה מנוסחת בקשה. מה שהתוכנה יודעת — מלא; מה שהיא
        אינה יודעת — נשאר ריק ומסומן ככזה בראש הקובץ.{" "}
        <Link to={`/cases/${encodeURIComponent(caseKey)}`}>חזרה לתיק</Link>
      </p>

      <div className="doc-toolbar">
        <button type="button" className="btn-primary" onClick={copy}>
          העתק את הייצוא
        </button>
        <a
          className="btn-secondary"
          href={api.cases.exportMotionUrl(caseKey)}
          download={file}
        >
          שמור כקובץ טקסט
        </a>
        {/* SC 4.1.3: the outcome of the copy is announced, not only shown. */}
        <span role="status" aria-live="polite">
          {copied ? "הועתק ללוח." : ""}
        </span>
      </div>

      {/*
        A textarea rather than a <pre>: it is selectable and scrollable by keyboard on every
        platform, which a styled block is not. Read-only because editing here would be
        edited into nothing — the file is what gets used.
      */}
      <textarea
        className="export-text"
        readOnly
        value={state.text}
        rows={24}
        dir="rtl"
        aria-label="ייצוא פרטי התיק לבקשה"
        onFocus={(e) => e.currentTarget.select()}
      />
    </>
  );
}
