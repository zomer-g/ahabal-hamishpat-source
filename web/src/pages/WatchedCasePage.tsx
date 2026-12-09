import { useEffect, useMemo } from "react";
import { Link, useNavigate, useParams } from "react-router-dom";

import { EmptyState, ErrorState, LoadingState } from "../components/Feedback";
import { CaseNo, HDate } from "../components/Num";
import { UpdateMark } from "../components/UpdateMark";
import { useTabTitle } from "../components/OpenTabs";
import { PublicDelayNotice } from "../components/PublicDelayNotice";
import { RetryNote } from "../components/RetryNote";
import { useApi } from "../hooks/useApi";
import { useSyncStatus } from "../hooks/useSyncStatus";
import { api, type WatchedCase, type WatchedDecision, type WatchedDecisions } from "../lib/api";

/**
 * One watched case, on its own screen.
 *
 * It exists because the list stopped being able to be both things. A list is for scanning ten
 * cases; a case is for reading one, and unfolding every decision of every case inline made the
 * first impossible in order to do the second badly. This is also the address a notification can
 * land on — "החלטה חדשה בתיק X" is only worth clicking if it opens X.
 *
 * Everything here comes from the published record, read with no certificate. That has two
 * consequences the screen states rather than implies: the record lags 48 hours, and the
 * documents are pictures of pages with no text layer to search or copy.
 */
export default function WatchedCasePage() {
  const { storageKey = "" } = useParams();
  const navigate = useNavigate();
  const activity = useSyncStatus();

  const { state, reload } = useApi(
    () => api.watched.decisions(storageKey),
    [storageKey],
  );

  const list = useApi(() => api.watched.list(), []);
  const watched = list.state.status === "ready"
    ? list.state.data.find((c) => c.storageKey === storageKey)
    : undefined;

  useTabTitle(
    watched?.nickname ??
      watched?.caseName ??
      (state.status === "ready" ? state.data.caseName : null) ??
      (watched ? `תיק ${watched.display}` : null),
  );

  const busy = (activity.status?.runningCases ?? []).includes(storageKey);

  // Re-read when anything about this case stops running — a check, or a document fetch.
  // Without it the screen shows the state from before the button was pressed, for ever.
  useEffect(() => {
    if (activity.finished > 0) {
      reload({ quiet: true });
      list.reload({ quiet: true });
    }
    // list.reload is stable per useApi; including it would re-run this on every render.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [activity.finished, reload]);

  async function check() {
    await api.watched.check(storageKey).catch(() => undefined);
    reload({ quiet: true });
    list.reload({ quiet: true });
  }

  async function remove() {
    // SC 3.3.4: destructive from the reader's point of view, and it takes the fetched
    // documents with it, so the confirmation says so and names the case.
    const label = watched?.display ?? storageKey;
    if (!window.confirm(`להסיר את התיק ${label} ממעקב? ההחלטות והמסמכים שנאספו יימחקו.`)) return;

    await api.watched.remove(storageKey).catch(() => undefined);
    navigate("/watched");
  }

  return (
    <>
      {/* The same breadcrumb the case screen uses, not a link of its own. SC 2.4.8 wants a
          reader to know where they are, and two screens that answer that differently make it
          harder rather than easier. */}
      <nav aria-label="מיקום" className="breadcrumbs">
        <ol>
          <li>
            <Link to="/watched">תיקים במעקב</Link>
          </li>
          <li aria-current="page">
            תיק <CaseNo value={watched?.display ?? storageKey} />
          </li>
        </ol>
      </nav>

      <Heading watched={watched} data={state.status === "ready" ? state.data : null} />

      <div className="case-card-state">
        <UpdateMark
          lastSyncedAt={watched?.lastCheckedAt}
          syncing={busy}
          problem={watched?.lastProblem}
        />
        <button type="button" className="btn-secondary btn-small" disabled={busy} onClick={() => void check()}>
          בדקו עכשיו את התיק באתר הציבורי
        </button>
        <button type="button" className="btn-secondary btn-small" onClick={() => void remove()}>
          הסירו את התיק מהמעקב
        </button>
      </div>

      {watched?.lastProblem && !busy && (
        <p className="case-card-blocked">{watched.lastProblem}</p>
      )}

      {watched?.note && <p className="prose text-muted">{watched.note}</p>}

      <PublicDelayNotice />

      {state.status === "loading" && <LoadingState>טוען את ההחלטות…</LoadingState>}
      {state.status === "error" && <ErrorState>{state.message}</ErrorState>}
      {state.status === "ready" && <Decisions data={state.data} storageKey={storageKey} />}
    </>
  );
}

function Heading({ watched, data }: { watched?: WatchedCase; data: WatchedDecisions | null }) {
  const name = watched?.nickname ?? watched?.caseName ?? data?.caseName ?? null;
  const court = watched?.court ?? data?.court ?? null;
  const number = watched?.display ?? data?.display ?? "";

  return (
    <>
      <h1>
        {name ? `${name} — ` : ""}תיק <CaseNo value={number} />
      </h1>
      {watched?.nickname && watched.caseName && <p className="prose">{watched.caseName}</p>}
      {court && <p className="prose">{court}</p>}
    </>
  );
}

/**
 * The decisions this machine holds for the case.
 *
 * Three answers and not two, because the same empty list means three different things: nobody
 * has managed to read the case, the case was read and has nothing published, or a read came
 * back partial. Only one of those means nothing has happened.
 */
function Decisions({ data, storageKey }: { data: WatchedDecisions; storageKey: string }) {
  const columns = useMemo(() => {
    // The site's own column ids, in the site's own order, taken from the rows themselves.
    // Nothing is mapped onto fields chosen here: a mapping written against columns nobody
    // catalogued is how a "תאריך הגשה" ends up displayed as a "תאריך החלטה".
    const first = data.decisions[0];
    if (!first) return [];

    // The three action columns carry buttons rather than text, and the row renders them as
    // its own controls — a column of dashes beside them says nothing.
    return Object.keys(first.fields).filter((id) => first.fields[id]?.trim() || !/^\d+$/.test(id));
  }, [data.decisions]);

  if (!data.collected) {
    return (
      <EmptyState>
        התיק טרם נקרא מהאתר הציבורי במחשב הזה
        {data.problem ? ` — ${data.problem}` : ""}.
      </EmptyState>
    );
  }

  if (data.decisions.length === 0) {
    return (
      <EmptyState>
        האתר הציבורי נקרא ולא נמצאו בו החלטות שפורסמו בתיק זה. החלטה שניתנה בימים האחרונים
        עשויה טרם להתפרסם.
      </EmptyState>
    );
  }

  return (
    <>
      <div className="list-head">
        <h2>
          ההחלטות שפורסמו — <bdi className="num">{data.decisions.length}</bdi>
        </h2>
        {data.collectedAt && (
          <p className="text-muted">
            נקרא מהאתר הציבורי · <HDate value={data.collectedAt} withTime />
          </p>
        )}
      </div>

      {/* Above the rows, never instead of them: a partial read still leaves the best answer
          this machine has. */}
      {data.problem && <p className="notice">{data.problem}</p>}

      <div className="table-scroll">
        <table className="timeline-table">
          <caption className="sr-only">
            החלטות שפורסמו בתיק, בשמות העמודות של אתר נט המשפט
          </caption>
          <thead>
            <tr>
              {columns.map((id) => (
                <th key={id} scope="col">
                  {label(data.decisions[0], id)}
                </th>
              ))}
              <th scope="col">מסמך</th>
              <th scope="col">נראה כאן לראשונה</th>
            </tr>
          </thead>
          <tbody>
            {data.decisions.map((decision) => (
              <tr key={decision.id}>
                {columns.map((id) => (
                  <td key={id}>
                    {decision.fields[id]?.trim() || <span className="text-muted">—</span>}
                  </td>
                ))}
                <td>
                  <DocumentCell decision={decision} storageKey={storageKey} />
                </td>
                <td>
                  <HDate value={decision.firstSeenAt} withTime />
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </>
  );
}

function label(decision: WatchedDecision, id: string): string {
  // The header carries the grid's sort marker glued into it ("תאריך מתן החלטה 1"), which is
  // the site's own text and moves when columns are reordered. Trimmed of the marker only —
  // never replaced with a name chosen here.
  return (decision.labels[id]?.trim() || id).replace(/\s+\d+$/, "");
}

/**
 * The document behind one decision: a way to its own screen, which shows it in the application.
 *
 * Four states, and the two that are easy to conflate are the ones that matter. A decision the
 * site published without a document and a decision nobody has fetched yet are both "no file
 * here", and only the second is worth a link.
 *
 * A link to a screen, and not what it used to be. The copy already here opened with
 * `target="_blank"`, which the main window refuses like every new window — so it did nothing.
 * The download was a button whose job ran in the background while this cell went on showing
 * the reason the previous attempt had failed, which read as a button that did nothing either.
 */
function DocumentCell({ decision, storageKey }: { decision: WatchedDecision; storageKey: string }) {
  const to = `/watched/${encodeURIComponent(storageKey)}/decisions/${encodeURIComponent(decision.id)}`;

  if (!decision.hasDocument) {
    return <span className="text-muted">לא צורף מסמך</span>;
  }

  if (decision.document) {
    return (
      <>
        <Link to={to}>פתחו את המסמך</Link>
        <br />
        <span className="text-muted">
          <bdi className="num">{decision.document.pages}</bdi> עמודים ·{" "}
          <HDate value={decision.document.downloadedAt} withTime />
        </span>
        {/* Said, not inferred from the source's name. Nothing in these files can be searched,
            copied or read aloud, and a reader who assumes otherwise gets silence. */}
        <br />
        <span className="text-muted">תמונות עמוד, ללא שכבת טקסט</span>
      </>
    );
  }

  return (
    <>
      {/* The press is the request, so the screen it opens starts the fetch at once. */}
      <Link to={to} state={{ start: true }}>
        הורידו והציגו את המסמך
      </Link>
      {/* Offered again with the reason the last attempt failed. A link repeated in silence
          invites the same wait and the same result. */}
      {decision.problem && (
        <>
          <br />
          <span className="text-muted doc-problem">
            ההורדה הקודמת נכשלה: {decision.problem}
            {decision.retrying && <RetryNote />}
          </span>
        </>
      )}
    </>
  );
}
