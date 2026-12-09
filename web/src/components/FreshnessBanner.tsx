import { Link } from "react-router-dom";

import type { BannerContent } from "./AppBanners";
import { useCaseData } from "../hooks/useCaseData";
import type { SyncActivity } from "../hooks/useSyncStatus";
import { api, type DocumentCoverage, type RunningSync, type SyncStatus } from "../lib/api";

function timeOnly(iso: string): string {
  return new Intl.DateTimeFormat("he-IL", { hour: "2-digit", minute: "2-digit" }).format(new Date(iso));
}

function dateAndTime(iso: string): string {
  return new Intl.DateTimeFormat("he-IL", {
    day: "2-digit",
    month: "2-digit",
    year: "numeric",
    hour: "2-digit",
    minute: "2-digit",
  }).format(new Date(iso));
}

/**
 * A fraction, in one bidi isolate.
 *
 * One isolate around the pair and not one around each number: the slash between two isolated
 * runs is neutral, so the algorithm orders them right-to-left and draws "0/3" as "3/0".
 */
function Fraction({ done, total }: { done: number; total: number }) {
  return (
    <bdi className="num">
      {done}/{total}
    </bdi>
  );
}

/**
 * What is on this machine of the case, as the end of a sentence — or nothing, when the lists
 * name no documents or the case could not be counted.
 *
 * Said because "מעודכן" alone was read as "everything is here", and it was not: the sync ends
 * when the lists land, and the files behind them come down afterwards.
 */
function DocumentsWords({ documents }: { documents: DocumentCoverage | null | undefined }) {
  if (!documents) return null;

  const notRead = documents.portalCollected === false;
  const missing = Math.max(documents.known - documents.local, 0);

  if (documents.known === 0 && !notRead) return null;

  if (missing === 0 && !notRead) {
    return <>{" · "}כל <bdi className="num">{documents.known}</bdi> המסמכים במחשב</>;
  }

  return (
    <>
      {documents.known > 0 && (
        <>
          {" · "}
          <bdi className="num">{documents.local}</bdi> מתוך{" "}
          <bdi className="num">{documents.known}</bdi> מסמכים במחשב
          {documents.failed > 0 && (
            <>
              {" "}(<bdi className="num">{documents.failed}</bdi> לא ירדו וינוסו שוב)
            </>
          )}
          {missing - documents.failed > 0 && (
            <>
              {", "}
              <bdi className="num">{missing - documents.failed}</bdi> טרם ירדו
            </>
          )}
        </>
      )}
      {notRead && <>{" · "}דיונים, כתבי טענות ובקשות טרם נאספו מנט המשפט</>}
    </>
  );
}

/**
 * Roughly how long is left, in words.
 *
 * Measured against the live server, not guessed: a list call is about 25 seconds and a
 * document about 70. Without saying so, "רשימות 1/3" after a minute reads as a hang — which
 * is exactly how it was first reported.
 */
function estimate(stage: string, completed: number, total: number): string | null {
  const remaining = total > 0 ? Math.max(total - completed, 0) : 0;
  const seconds = stage === "מסמכים" ? remaining * 70 : remaining * 25;

  if (seconds >= 90) return `כ־${Math.ceil(seconds / 60)} דקות`;
  return seconds > 0 ? `כ־${seconds} שניות` : null;
}

/**
 * The case's storage key, when the reader is on a case screen.
 *
 * Read from the path rather than from useParams, because this renders in the application
 * chrome — above the router's own routes, where there are no params to read.
 */
function caseKeyOf(pathname: string): string | null {
  const match = /^\/cases\/([^/]+)/.exec(pathname);
  return match ? decodeURIComponent(match[1]) : null;
}

/**
 * How current the case in front of you is.
 *
 * It exists because local-first has one honest cost: what you are looking at may not be what
 * the court holds right now. In a legal tool that is not a detail to leave implicit — a
 * lawyer reading a case needs to know whether it came from disk or from the server, and if
 * from disk, how old.
 *
 * **Returns content only on the screen of the case it is describing.** The provider keeps the
 * last case opened and nothing ever cleared it, so this used to follow the reader around:
 * leave a case for the case list and the strip kept announcing that case's sync over a list
 * of ten others — at one point naming one case while the row underneath named a different
 * one. A sentence about something not on screen is worse than no sentence, because it is
 * read as being about what *is*.
 */
export function useCaseStrip(pathname: string): BannerContent | null {
  const { freshness, refresh, cancel, caseKey } = useCaseData();

  const onThisCase = caseKey !== null && caseKeyOf(pathname) === caseKey;
  if (!onThisCase || freshness.kind === "none") return null;

  if (freshness.kind === "loading") {
    return { tone: "local", mark: "◷", text: <>טוען מידע מקומי…</> };
  }

  const caseLabel =
    "caseDisplay" in freshness && freshness.caseDisplay ? (
      <>
        תיק <bdi className="num">{freshness.caseDisplay}</bdi>
        {" · "}
      </>
    ) : null;

  if (freshness.kind === "syncing") {
    const { job, syncedAt } = freshness;
    const left = estimate(job.stage, job.completed, job.total);

    return {
      tone: "working",
      mark: "◐",
      spin: true,
      // SC 2.2.3 forbids time limits; the counterpart is that the user decides when to
      // stop. Cancelling keeps everything already fetched.
      actions: (
        <button type="button" className="freshness-action" onClick={() => void cancel()}>
          עצור סנכרון
        </button>
      ),
      text: (
        <>
          {caseLabel}
          <strong>מוצג מידע מקומי</strong>
          {syncedAt ? (
            <> מ־<bdi className="num">{dateAndTime(syncedAt)}</bdi></>
          ) : (
            <> (טרם סונכרן)</>
          )}
          {" · "}מתעדכן מהשרת
          {job.total > 0 && (
            <>
              {" — "}
              {job.stage} <Fraction done={job.completed} total={job.total} />
            </>
          )}
          {left && <> · נותרו {left}</>}
          {/* The portal half runs alongside the API half rather than after it, so it needs
              its own words — otherwise its progress would overwrite the document count and
              back again, several times a second. */}
          {job.portalStage && <> · {job.portalStage}</>}
        </>
      ),
    };
  }

  if (freshness.kind === "synced") {
    // A note is not a failure. It says the sync worked and something about it is worth
    // knowing — a case the API refuses and the portal serves being the reason this exists.
    //
    // And the lists landing is not the files being here. "מעודכן מהשרת" said over a case none
    // of whose documents had come down yet is what sent a lawyer into an empty case, so until
    // they have, the row says the lists were updated and counts what is still on its way.
    const docs = freshness.documents;
    const incomplete = docs ? !docs.complete : false;

    return {
      tone: freshness.note || incomplete ? "local" : "done",
      mark: incomplete ? "⤓" : freshness.note ? "⛁" : "✓",
      text: (
        <>
          {caseLabel}
          <strong>{incomplete ? "רשימות התיק עודכנו" : "מעודכן מהשרת"}</strong> · הסנכרון
          הסתיים בשעה <bdi className="num">{timeOnly(freshness.at)}</bdi>
          <DocumentsWords documents={docs} />
          {freshness.note && <> · {freshness.note}</>}
        </>
      ),
    };
  }

  if (freshness.kind === "paused") {
    // Not drawn as a failure: nothing went wrong with the case. The card is out, so nothing
    // reached for it — no PIN prompt, no attempt — and the row says what is shown instead.
    return {
      tone: "local",
      mark: "○",
      text: (
        <>
          {caseLabel}
          <strong>מוצג מידע מקומי</strong>
          {freshness.syncedAt ? (
            <> מ־<bdi className="num">{dateAndTime(freshness.syncedAt)}</bdi></>
          ) : (
            <> (טרם סונכרן)</>
          )}
          {" · "}
          {freshness.message}
        </>
      ),
    };
  }

  if (freshness.kind === "failed") {
    return {
      tone: "failed",
      mark: "!",
      actions: (
        <button type="button" className="freshness-action" onClick={refresh}>
          נסה לסנכרן שוב
        </button>
      ),
      text: (
        <>
          {caseLabel}
          <strong>מוצג מידע מקומי</strong>
          {freshness.syncedAt && (
            <> מ־<bdi className="num">{dateAndTime(freshness.syncedAt)}</bdi></>
          )}
          {" · "}
          {freshness.message}
        </>
      ),
    };
  }

  // Local, with no sync in flight.
  return {
    tone: "local",
    mark: "⛁",
    actions: (
      <button type="button" className="freshness-action" onClick={refresh}>
        סנכרן עכשיו
      </button>
    ),
    text: (
      <>
        {caseLabel}
        <strong>מוצג מידע מקומי</strong>
        {freshness.syncedAt ? (
          <>
            {" · "}סונכרן לאחרונה <bdi className="num">{dateAndTime(freshness.syncedAt)}</bdi>
            <DocumentsWords documents={freshness.documents} />
          </>
        ) : (
          <> · תיק זה טרם סונכרן מהשרת</>
        )}
      </>
    ),
  };
}

/**
 * Which list the line is about.
 *
 * The band of last resort speaks on every screen that has nothing more specific to say —
 * including the watch list, which is a different set of cases entirely. "3 תיקים טרם סונכרנו"
 * read over a screen full of watched cases is a sentence about something not on screen, and
 * that is exactly the failure this strip was rebuilt to stop: it is read as being about what
 * *is*. Four words fix it everywhere at once.
 */
const ListName = <>התיקים שלי · </>;

/**
 * What a running job is called, and whether its own stage is worth repeating.
 *
 * The two shapes of job describe themselves very differently, and reading one template over
 * both produced a line that said the same thing three times: "משלים מסמכים ברקע · תיק
 * 12345-05-26 — משלים מסמכים מנט המשפט". A per-case job's stage is a bare noun — "רשימות",
 * "מסמכים" — that means nothing without the case in front of it, so the strip supplies the
 * case. A background job's stage is already a whole sentence naming the case it has reached,
 * so the strip supplies only the framing and gets out of the way.
 */
function runningWords(running: RunningSync): {
  lead: string;
  background: boolean;
  /** False when the server's stage would only repeat the lead. */
  showStage: boolean;
} {
  switch (running.kind) {
    case "document":
      return { lead: "מוריד מסמך", background: false, showStage: true };
    case "allCases":
      return { lead: "מסנכרן את כל התיקים", background: false, showStage: false };
    case "sweep":
      return { lead: "ברקע: משלים מסמכים", background: true, showStage: false };
    // A public check is not a sync, and calling it one would undo the distinction the whole
    // watch feature rests on: this reads what נט המשפט published to everybody, with no card
    // and no identity, and it sees only what has been published. One word, and it is the word
    // that says which of the three sources is being read.
    case "watch":
      return { lead: "בודק באתר הציבורי", background: false, showStage: false };
    case "watchAll":
      return { lead: "ברקע: בודק תיקים במעקב", background: true, showStage: false };
    // A published decision being fetched to this machine. It used to fall through to the
    // default and read "מסנכרן" with no case beside it and "עצור סנכרון" at the end — while
    // nothing about the lawyer's own cases was happening at all, and no card was involved.
    case "watchDocument":
      return { lead: "מוריד החלטה מהאתר הציבורי", background: false, showStage: false };
    default:
      return { lead: "מסנכרן", background: false, showStage: true };
  }
}

/**
 * What the whole tracked list is doing, in one row.
 *
 * The three questions a lawyer opening this application actually has — is it working right
 * now, what has not been brought up to date, and when did the last update finish — answered
 * in that order of urgency, one at a time. It is the band of last resort: it speaks whenever
 * neither an update nor the case on screen has something to say.
 *
 * The order the states are tested in is the load-bearing part. A refusal outranks a date, so
 * a list containing one case נט המשפט would not serve can never summarise itself as "הכול
 * מעודכן" — the same rule the individual cards follow, and the reason `freshness.ts` puts
 * `blocked` above every timestamp.
 */
export function useSyncStatusStrip(activity: SyncActivity): BannerContent | null {
  const status = activity.status;
  if (!status) return null;

  if (status.running) return runningContent(status.running, status);

  // Nothing is running. What remains is a statement about the list itself.
  if (status.cases.total === 0) return null;

  // `failed` and `neverSynced` count only the cases that update by themselves, which are also
  // the only ones "סנכרנו" reaches. The rest are said apart, once, at the end of the line.
  const { failed, neverSynced, off } = status.cases;
  const offNote = <OffNote off={off} />;

  if (failed > 0) {
    return {
      tone: "failed",
      mark: "!",
      actions: <SyncEverything label="נסו שוב" />,
      text: (
        <>
          {ListName}
          <strong>
            {failed === 1 ? "תיק אחד" : <><bdi className="num">{failed}</bdi> תיקים</>} לא ניתן
            לעדכן
          </strong>
          {neverSynced > 0 && (
            <>
              {" · "}
              <bdi className="num">{neverSynced}</bdi> טרם סונכרנו
            </>
          )}
          {offNote}
          {" · "}
          <Link className="freshness-link" to="/">
            מה חסר בכל תיק
          </Link>
        </>
      ),
    };
  }

  // A pass that ended badly without leaving a problem on any single case — cancelled part
  // way, or stopped before it reached anything. "אין מה לדווח" and "לא הצלחנו לשאול" are
  // not the same answer, and only one of them means the list is current.
  if (status.lastOutcome === "failed" && status.lastProblem) {
    return {
      tone: "failed",
      mark: "!",
      actions: <SyncEverything label="נסו שוב" />,
      text: (
        <>
          {ListName}
          <strong>הסנכרון האחרון לא הושלם</strong>
          {" · "}
          {status.lastProblem}
        </>
      ),
    };
  }

  if (neverSynced > 0) {
    // With some cases switched off, "סנכרנו הכול" and "N תיקים טרם סונכרנו" both claim the
    // whole list. Neither is true: the button reaches only the cases that update by
    // themselves, so the count and the label name exactly those.
    const partial = off > 0;
    return {
      tone: "local",
      mark: "⛁",
      actions: <SyncEverything label={partial ? "סנכרנו את התיקים המתעדכנים" : "סנכרנו הכול"} />,
      text: (
        <>
          {ListName}
          <strong>
            {neverSynced === 1 ? (
              partial ? "תיק אחד שמתעדכן אוטומטית טרם סונכרן" : "תיק אחד טרם סונכרן"
            ) : (
              <>
                <bdi className="num">{neverSynced}</bdi>{" "}
                {partial ? "תיקים שמתעדכנים אוטומטית טרם סונכרנו" : "תיקים טרם סונכרנו"}
              </>
            )}
          </strong>
          {offNote}
          {status.lastFinishedAt && (
            <>
              {" · "}הסנכרון האחרון הסתיים ב־
              <bdi className="num">{dateAndTime(status.lastFinishedAt)}</bdi>
            </>
          )}
        </>
      ),
    };
  }

  // Every case switched off. Nothing will move by itself, and "מעודכנים" would be a claim
  // about cases nobody has asked for — so the line says what is true and what to do.
  if (off === status.cases.total) {
    return {
      tone: "local",
      mark: "⛁",
      text: (
        <>
          {ListName}
          <strong>עדכון אוטומטי כבוי בכל התיקים</strong> · פתחו תיק כדי לעדכן אותו, או הפעילו
          עדכון אוטומטי בכרטיס שלו
        </>
      ),
    };
  }

  // Everything that updates by itself has been brought back at least once, and nothing was
  // refused. Said only when there is a finish to point at: "up to date" with no timestamp
  // behind it is a claim rather than a report.
  if (!status.lastFinishedAt) return null;

  // Brought back, but not all here. The lists of every case are in and some of the files
  // behind them are not on this machine yet — "כל התיקים שלי מעודכנים" over that was the
  // claim a lawyer opened a case to disprove.
  const incomplete = status.cases.incomplete ?? 0;
  if (incomplete > 0) {
    return {
      tone: "local",
      mark: "⤓",
      text: (
        <>
          {ListName}
          <strong>
            {incomplete === 1 ? (
              "בתיק אחד עדיין חסרים מסמכים במחשב"
            ) : (
              <>
                ב־<bdi className="num">{incomplete}</bdi> תיקים עדיין חסרים מסמכים במחשב
              </>
            )}
          </strong>
          {" · "}רשימות התיקים עודכנו, אך לא כל המסמכים ירדו עדיין · הסנכרון האחרון הסתיים ב־
          <bdi className="num">{dateAndTime(status.lastFinishedAt)}</bdi>
          {offNote}
        </>
      ),
    };
  }

  return {
    tone: "done",
    mark: "✓",
    text: (
      <>
        <strong>
          {off > 0 ? "כל התיקים שמתעדכנים אוטומטית מעודכנים" : "כל התיקים שלי מעודכנים"}
        </strong>{" "}
        · הסנכרון האחרון הסתיים ב־
        <bdi className="num">{dateAndTime(status.lastFinishedAt)}</bdi>
        {offNote}
      </>
    ),
  };
}

/** "· 180 תיקים עם עדכון אוטומטי כבוי", or nothing when every case updates by itself. */
function OffNote({ off }: { off: number }) {
  if (off === 0) return null;
  return (
    <>
      {" · "}
      {off === 1 ? "תיק אחד" : <><bdi className="num">{off}</bdi> תיקים</>} עם עדכון אוטומטי כבוי
    </>
  );
}

function runningContent(running: RunningSync, status: SyncStatus): BannerContent {
  const { lead, background, showStage } = runningWords(running);

  // Never for background work. It is paced deliberately and yields to anything the user is
  // waiting on, so "נותרו כ-5 דקות" would be a countdown to something nobody is counting —
  // and it would be wrong the moment a case sync takes the card back.
  const left = background ? null : estimate(running.stage, running.completed, running.total);

  return {
    tone: background ? "local" : "working",
    mark: background ? "⤓" : "◐",
    spin: !background,
    // Background work is deliberately not announced. It ticks through every document of
    // every case, so a live region would interrupt a screen-reader user continuously about
    // work they did not ask for and cannot usefully act on. It is visible, it is described
    // in full on the settings screen, and it can be switched off there.
    live: background ? "off" : "polite",
    actions: (
      // "עצור סנכרון" only over a sync. Reading the public site is not one, and a button that
      // calls it one is half of how the strip came to say nothing about what was running.
      <CancelJob
        jobId={running.jobId}
        label={
          background || running.kind === "watch" || running.kind === "watchDocument"
            ? "עצור"
            : "עצור סנכרון"
        }
      />
    ),
    text: (
      <>
        <strong>{lead}</strong>
        {running.caseDisplay && (
          <>
            {" · "}תיק <bdi className="num">{running.caseDisplay}</bdi>
          </>
        )}
        {/* The pass's own counter, borrowed from beside the running job rather than instead
            of it: "רשימות 2/3" says what is happening this second, "4/10 תיקים" says how far
            along the pass is, and dropping either one loses a different question. */}
        {status.pass && status.pass.total > 0 && running.kind !== "allCases" && (
          <>
            {" ("}
            <Fraction done={status.pass.completed} total={status.pass.total} /> תיקים{")"}
          </>
        )}
        {running.total > 0 && (
          <>
            {" — "}
            {showStage && <>{running.stage} </>}
            <Fraction done={running.completed} total={running.total} />
          </>
        )}
        {left && <> · נותרו {left}</>}
        {running.portalStage && <> · {running.portalStage}</>}
        {running.currentItem && background && <> · {running.currentItem}</>}
      </>
    ),
  };
}

/**
 * The sync, reduced to what fits at the end of somebody else's row.
 *
 * Used when the update band has taken the strip. Only one row is ever drawn, and an update
 * in flight outranks everything — but a sync that vanished from the screen for the duration
 * would leave the lawyer watching a progress bar that is not the one they are waiting for.
 */
export function compactSync(activity: SyncActivity): React.ReactNode | null {
  const running = activity.status?.running;
  if (!running) return null;

  const { lead } = runningWords(running);

  return running.total > 0 ? (
    <>
      {" · "}
      {lead} <Fraction done={running.completed} total={running.total} />
    </>
  ) : (
    <>
      {" · "}
      {lead}
    </>
  );
}

function CancelJob({ jobId, label }: { jobId: string; label: string }) {
  return (
    <button
      type="button"
      className="freshness-action"
      onClick={() => void api.jobs.cancel(jobId).catch(() => undefined)}
    >
      {label}
    </button>
  );
}

/**
 * Asks for every tracked case, once.
 *
 * Deliberately fire-and-forget: the pass reports itself through this very strip a moment
 * later, so a spinner on the button would be a second, shorter-lived answer to a question
 * the row above already answers.
 */
function SyncEverything({ label }: { label: string }) {
  return (
    <button
      type="button"
      className="freshness-action"
      onClick={() => void api.cases.syncAll().catch(() => undefined)}
    >
      {label}
    </button>
  );
}
