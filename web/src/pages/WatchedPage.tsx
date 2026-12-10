import { useEffect, useId, useMemo, useRef, useState } from "react";
import { Link } from "react-router-dom";

import { EmptyState, ErrorState, LoadingState } from "../components/Feedback";
import { CaseNo, HDate } from "../components/Num";
import { UpdateMark } from "../components/UpdateMark";
import { PublicDelayNotice } from "../components/PublicDelayNotice";
import { useApi } from "../hooks/useApi";
import { useSyncStatus } from "../hooks/useSyncStatus";
import { summarise, updateStatus } from "../lib/freshness";
import { api, type WatchedCase } from "../lib/api";

/**
 * The watch list: cases followed through the published record, with no standing in any.
 *
 * Built as the case list is built, and that is the point of the shape rather than a
 * resemblance for its own sake. A list is for scanning — which cases are being watched, which
 * have something new, which could not be read — and a screen that answered that by unfolding
 * every decision of every case inline answered a different question badly. Reading one case is
 * its own screen, at its own address, which is also what a notification can land on.
 *
 * A watched case is not a tracked one and the screen never lets that blur: it is read by a
 * browser carrying no certificate, and it holds only what נט המשפט publishes to everybody.
 * The published record also lags — see PublicDelayNotice — so "nothing new" here never means
 * "nothing happened", and that sentence is printed rather than implied.
 */
export default function WatchedPage() {
  const { state, reload } = useApi(() => api.watched.list(), []);
  const activity = useSyncStatus();
  const [query, setQuery] = useState("");
  const searchId = useId();

  const cases = state.status === "ready" ? state.data : [];
  const running = useMemo(
    () => new Set(activity.status?.runningCases ?? []),
    [activity.status],
  );

  // Re-read when a check stops, whatever it stopped as.
  //
  // Without this the screen is the exact trap the status strip was rebuilt to close, on a new
  // screen: adding a case starts its first check, the list is re-read a second before the
  // check has anything to show, and the card then says "טרם עודכן" indefinitely over a case
  // that was read successfully seconds later. Observed live, with five decisions on the disk
  // and the card denying them.
  //
  // Quietly, so a pass over ten watched cases does not blink the list through "טוען…" once
  // per case.
  useEffect(() => {
    if (activity.finished > 0) reload({ quiet: true });
  }, [activity.finished, reload]);

  const shown = useMemo(() => {
    const needle = query.trim().toLowerCase();
    if (!needle) return cases;

    return cases.filter((watched) =>
      [watched.display, watched.nickname, watched.caseName, watched.court, watched.note]
        .filter(Boolean)
        .some((value) => value!.toLowerCase().includes(needle)),
    );
  }, [cases, query]);

  const summary = useMemo(
    () =>
      summarise(
        cases.map((c) =>
          updateStatus(c.lastCheckedAt, new Date(), running.has(c.storageKey), c.lastProblem),
        ),
      ),
    [cases, running],
  );

  return (
    <>
      <h1>תיקים במעקב</h1>

      <p className="prose">
        תיקים שאתם עוקבים אחריהם מהמידע ש<strong>נט המשפט מפרסם לכולם</strong> — בלי כרטיס חכם,
        בלי הזדהות, וגם כשאינכם צד לתיק. מה שנקרא כאן הוא ההחלטות ופסקי הדין שפורסמו, ולא תיק
        בית המשפט המלא.
      </p>

      <PublicDelayNotice />

      <AddWatchedForm onAdded={() => reload({ quiet: true })} />

      {state.status === "loading" && <LoadingState>טוען את רשימת המעקב…</LoadingState>}
      {state.status === "error" && <ErrorState>{state.message}</ErrorState>}

      {state.status === "ready" && (
        <>
          <div className="list-head">
            <h2>כל התיקים במעקב</h2>
            <p className="text-muted" role="status">
              {cases.length === 0
                ? "אין תיקים במעקב"
                : `${cases.length} תיקים · ${summary}`}
            </p>
          </div>

          {/* Only once the list is long enough for finding to be a problem, exactly as the
              case list does it. A search box over three cards is furniture. */}
          {cases.length > 6 && (
            <div className="field">
              <label htmlFor={searchId}>חיפוש תיק</label>
              <input
                id={searchId}
                value={query}
                onChange={(e) => setQuery(e.target.value)}
                placeholder="שם תיק, מספר, בית משפט"
                autoComplete="off"
              />
            </div>
          )}

          {cases.length === 0 ? (
            <EmptyState>
              אין תיקים במעקב. הוסיפו מספר תיק למעלה כדי לעקוב אחרי ההחלטות שמתפרסמות בו.
            </EmptyState>
          ) : shown.length === 0 ? (
            <EmptyState>אין תיק במעקב שתואם את החיפוש.</EmptyState>
          ) : (
            <ul className="case-cards">
              {shown.map((watched) => (
                <WatchedCard
                  key={watched.storageKey}
                  watched={watched}
                  busy={running.has(watched.storageKey)}
                />
              ))}
            </ul>
          )}
        </>
      )}
    </>
  );
}

/**
 * One watched case, at a glance.
 *
 * The same card the case list uses, carrying the answers to the same three questions: what is
 * it, what is in it, and how current is that. What it deliberately does not carry is the
 * decisions themselves — those are the case's own screen.
 */
function WatchedCard({ watched, busy }: { watched: WatchedCase; busy: boolean }) {
  // Null rather than a fallback: the heading already ends with the number, so a fallback of
  // "תיק <number>" reads as "תיק 99887-07-26 — תיק 99887-07-26" for every case the site has
  // not named yet — which is every case on the day it is added.
  const title = watched.nickname ?? watched.caseName ?? null;

  return (
    <li className="case-card">
      <h3>
        {/* SC 2.4.9: the link text alone identifies the case — never a bare "פתח". */}
        <Link to={`/watched/${encodeURIComponent(watched.storageKey)}`}>
          {title ? `${title} — ` : ""}תיק <CaseNo value={watched.display} />
        </Link>
      </h3>

      {watched.caseName && watched.nickname && <p>{watched.caseName}</p>}
      {watched.court && <p>{watched.court}</p>}
      {watched.note && <p className="text-muted">{watched.note}</p>}

      {/* Said on the card, not only inside the case. Someone scanning ten of them has to see
          which ones nothing could read and why, without opening each to find out. */}
      {watched.lastProblem && !busy && (
        <p className="case-card-blocked">{watched.lastProblem}</p>
      )}

      {watched.lastCheckedAt && !watched.lastProblem && (
        <p>
          {watched.decisionCount === 0 ? (
            "לא פורסמו החלטות בתיק זה"
          ) : (
            <>
              <bdi className="num">{watched.decisionCount}</bdi> החלטות שפורסמו
            </>
          )}
        </p>
      )}

      <div className="case-card-state">
        {/* The same component and the same words the tracked cases use, so "עודכן היום" means
            one thing across the application — and so, more to the point, does "לא ניתן
            לעדכן". */}
        <UpdateMark
          lastSyncedAt={watched.lastCheckedAt}
          syncing={busy}
          problem={watched.lastProblem}
        />
      </div>
    </li>
  );
}

/**
 * Adds a case to the watch list.
 *
 * No identity field and no search across identities, unlike the tracked list's form — there is
 * nothing to search. The published record has one version of a case and it belongs to nobody,
 * which is the entire point of watching it this way.
 */
function AddWatchedForm({ onAdded }: { onAdded: () => void }) {
  const numberId = useId();
  const nicknameId = useId();
  const noteId = useId();
  const helpId = useId();

  const [caseNumber, setCaseNumber] = useState("");
  const [nickname, setNickname] = useState("");
  const [note, setNote] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [status, setStatus] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const numberRef = useRef<HTMLInputElement>(null);

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    setError(null);
    setStatus(null);
    setBusy(true);

    try {
      const added = await api.watched.add(caseNumber, nickname || undefined, note || undefined);

      setCaseNumber("");
      setNickname("");
      setNote("");
      setStatus(
        `התיק ${added.display} נוסף למעקב. הבדיקה הראשונה רצה עכשיו, ומה שיימצא בה נקבע ` +
          "כנקודת התחלה — התראות יישלחו על מה שיתווסף אחריה.",
      );
      onAdded();
    } catch (e) {
      // SC 3.3.1 / 3.3.3: name the field, say what is wrong, put focus back on it.
      setError(e instanceof Error ? e.message : "לא ניתן היה להוסיף את התיק למעקב.");
      numberRef.current?.focus();
    } finally {
      setBusy(false);
    }
  }

  return (
    <details className="manage-cases">
      <summary>הוספת תיק למעקב</summary>

      <form onSubmit={submit} className="card add-case-form" noValidate>
        <div className="field">
          <label htmlFor={numberId}>מספר תיק</label>
          <input
            id={numberId}
            ref={numberRef}
            value={caseNumber}
            onChange={(e) => setCaseNumber(e.target.value)}
            // SC 3.3.5: help that stays visible, not a placeholder that vanishes on typing.
            aria-describedby={helpId}
            aria-invalid={error ? true : undefined}
            autoComplete="off"
            dir="auto"
          />
          <p id={helpId} className="field-help">
            בתבנית מספר‑חודש‑שנה, למשל <bdi className="num">12345-05-26</bdi>, עם שנה בת שתי
            ספרות או ארבע. <strong>אפשר גם להדביק שורה שלמה</strong> — למשל{" "}
            <bdi>ת"פ 21001-08-21 מדינת ישראל נ' פלוני</bdi> — והמספר יילקח מתוכה.{" "}
            <strong>אין צורך בכרטיס חכם</strong>: הבדיקה נעשית מהמידע הפומבי בלבד ואינה מזוהה
            בשמכם.
          </p>
        </div>

        <div className="field">
          <label htmlFor={nicknameId}>כינוי לתיק (רשות)</label>
          <input
            id={nicknameId}
            value={nickname}
            onChange={(e) => setNickname(e.target.value)}
            autoComplete="off"
          />
        </div>

        <div className="field">
          <label htmlFor={noteId}>למה אתם עוקבים אחריו (רשות)</label>
          <input
            id={noteId}
            value={note}
            onChange={(e) => setNote(e.target.value)}
            autoComplete="off"
          />
          <p className="field-help">נשמר במחשב הזה בלבד ואינו נשלח לשום מקום.</p>
        </div>

        {error && (
          <p className="error-state" role="alert">
            {error}
          </p>
        )}

        <button type="submit" className="btn-primary" disabled={busy || caseNumber.trim() === ""}>
          {busy ? "מוסיף…" : "הוסיפו למעקב"}
        </button>

        {status && (
          <p className="notice" role="status" aria-live="polite">
            {status}
          </p>
        )}
      </form>
    </details>
  );
}

/** Re-exported so the detail screen can render the same dates the cards do. */
export { HDate };
