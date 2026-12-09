import { useEffect, useId, useMemo, useState } from "react";
import { Link } from "react-router-dom";

import { CaseListManager } from "../components/CaseListManager";
import { EmptyState, ErrorState, LoadingState } from "../components/Feedback";
import { CaseNo, HDate } from "../components/Num";
import { FavoriteStar } from "../components/FavoriteStar";
import { SyncSwitch } from "../components/SyncSwitch";
import { UpdateMark } from "../components/UpdateMark";
import { WhatsNew } from "../components/WhatsNew";
import { useApi } from "../hooks/useApi";
import { useSyncStatus } from "../hooks/useSyncStatus";
import { coreNumber, usePortalCaseNames } from "../hooks/usePortalCaseNames";
import { formatFullDate } from "../lib/calendar";
import { newestFirst } from "../lib/caseOrder";
import { summarise, updateStatus } from "../lib/freshness";
import { STATE_LABEL, STATE_MEANING, dedupeHearings, isOff, statusState } from "../lib/sittings";
import {
  api,
  type DocumentCoverage,
  type PortalCase,
  type PortalHearing,
  type TrackedCase,
} from "../lib/api";

/** How many upcoming hearings to put on the landing page before deferring to the calendar. */
const UPCOMING = 5;

/**
 * The one screen the application opens on: every case, its hearings, and how current it is.
 *
 * There were two screens — a dashboard that explained the architecture to someone who had
 * connected nothing, and a case list — and neither answered what a lawyer opens a legal
 * tool to find out. Three questions do, and they are all here:
 *
 *   what happened since I last looked · when am I next in court · is what I am reading current
 *
 * The third one is not decoration. Everything on every screen is drawn from disk and
 * refreshed behind you, which is what makes the application quick and is also its one
 * honest cost: what you are reading may not be what the court holds right now. So every
 * case says so in words, and a case that has never been fetched says *that*, because it
 * must never be mistaken for a case with nothing in it.
 */
export default function HomePage() {
  const { state, reload } = useApi(() => api.cases.list(), []);
  const portal = useApi(() => api.portal.snapshot(), []);
  const portalNames = usePortalCaseNames();
  const activity = useSyncStatus();
  const [query, setQuery] = useState("");
  const searchId = useId();

  const cases = state.status === "ready" ? state.data : [];

  // How many of each case's documents are on this machine. Without it a case whose lists had
  // landed read "עודכן" while its files were still on נט המשפט, and the lawyer who opened it
  // found nothing to read. A list that could not be counted leaves the marks as they were —
  // dated by the lists, never "complete".
  const coverageApi = useApi(() => api.cases.coverage(), []);
  const coverage: Record<string, DocumentCoverage> =
    coverageApi.state.status === "ready" ? coverageApi.state.data : {};
  const reloadCoverage = coverageApi.reload;

  // Re-read the list each time a sync stops, and each time a pass over every case finishes
  // one of them.
  //
  // Two signals because there are two shapes of work. A single case is its own job, and
  // `finished` counts those. A pass over every case is **one** job that walks them
  // internally — so watching only for jobs ending would re-read once, at the very end, and
  // with ten cases that is twenty minutes of a list reading "טרם עודכן" on everything before
  // it all changes at once. Which is precisely what "רק חלק מהתיקים סונכרנו" looks like from
  // the outside. The pass reports its progress as a count, so the count is the second signal.
  //
  // Both now come from the same poll the status strip reads, so the strip and the cards
  // under it cannot be a tick apart and say opposite things about the same moment.
  //
  // Quietly, so the list does not blink through "טוען…" once per case.
  useEffect(() => {
    if (activity.finished > 0) reload({ quiet: true });
  }, [activity.finished, reload]);

  const passProgress = activity.status?.pass?.completed ?? null;
  useEffect(() => {
    if (passProgress !== null && passProgress > 0) reload({ quiet: true });
  }, [passProgress, reload]);

  // Recounted whenever something that brings documents down moves on: a job ends, the pass
  // reaches another case, or the background download finishes a document or moves to the
  // next case. Counted from disk, and the server recounts only the cases whose files changed.
  const running = activity.status?.running;
  const downloadTick = [
    activity.finished,
    passProgress,
    running?.jobId,
    running?.completed,
    (activity.status?.downloadingCases ?? []).join(","),
  ].join("|");
  useEffect(() => {
    reloadCoverage({ quiet: true });
  }, [downloadTick, reloadCoverage]);

  const downloading = useMemo(
    () => new Set(activity.status?.downloadingCases ?? []),
    [activity.status],
  );

  // Folded before anything is drawn: the store can hold the same hearing twice, once from
  // before identities were stamped and once from after.
  const hearings = useMemo(
    () => (portal.state.status === "ready" ? dedupeHearings(portal.state.data.hearings) : []),
    [portal.state],
  );

  const shown = useMemo(() => {
    // The cases that update by themselves first, and each group newest first. After a scan
    // that left 180 of 197 switched off, the twenty being kept current were scattered through
    // the list among cards nobody asked for — and the store's own order, which is the portal's,
    // put the oldest case on top.
    //
    // Favourites above all of it: the lawyer's own choice of what belongs on top outranks
    // any order this program can infer.
    const ordered = [...cases].sort(
      (a, b) =>
        Number(b.favorite ?? false) - Number(a.favorite ?? false) ||
        Number(b.syncEnabled) - Number(a.syncEnabled) ||
        newestFirst(a, b),
    );

    const needle = query.trim().toLowerCase();
    if (!needle) return ordered;

    return ordered.filter((tracked) => {
      const name = portalNames.get(coreNumber(tracked.display));
      return [tracked.display, tracked.nickname, name?.caseName, name?.court]
        .filter(Boolean)
        .some((value) => value!.toLowerCase().includes(needle));
    });
  }, [cases, portalNames, query]);

  // Which cases something is running for, so those cards can say what is happening to them
  // rather than showing a timestamp that is about to change.
  //
  // The server answers this by storage key, which is the case's own identity. It used to be
  // matched by comparing the sweep's `currentItem` string against each case number, which
  // worked and was one formatting change away from silently marking nothing.
  const busy = useMemo(
    () => new Set(activity.status?.runningCases ?? []),
    [activity.status],
  );

  const summary = useMemo(
    () =>
      summarise(
        cases.map((c) =>
          updateStatus(
            c.lastSyncedAt,
            new Date(),
            busy.has(c.storageKey),
            c.lastSyncProblem,
            c.syncEnabled,
            coverage[c.storageKey] ?? null,
            downloading.has(c.storageKey),
          ),
        ),
      ),
    [cases, busy, coverage, downloading],
  );

  return (
    <>
      <h1>התיקים שלי</h1>

      <WhatsNew />

      {/* Side by side on a wide window, so the hearings no longer push the list a screen
          down. The hearings stay first in reading order: "when am I next in court" is still
          the question this screen is opened for, and only its position on the page moved. */}
      <div className="home-layout">
      <aside className="home-aside" aria-label="הדיונים הקרובים">
        <UpcomingHearings hearings={hearings} cases={cases} />
      </aside>

      <div className="home-main">

      {state.status === "loading" && <LoadingState>טוען את רשימת התיקים…</LoadingState>}
      {state.status === "error" && <ErrorState>{state.message}</ErrorState>}

      {state.status === "ready" && cases.length === 0 && (
        <EmptyState>
          עדיין אין תיקים ברשימה. <Link to="/setup">הריצו את ההגדרה הראשונית</Link> כדי למשוך
          את התיקים שלכם מנט המשפט.
        </EmptyState>
      )}

      {cases.length > 0 && (
        <>
          <div className="list-head">
            <h2>כל התיקים</h2>
            {/* Said once over the list rather than left to be counted off the cards. */}
            <p className="text-muted" role="status">
              {summary}
            </p>
          </div>

          {/* Offered only where it earns its place. Two cases do not need a search box, and
              one on screen would suggest this searches נט המשפט, which nothing here does. */}
          {cases.length > 6 && (
            <div className="field filter-search">
              <label htmlFor={searchId}>חיפוש תיק</label>
              <input
                id={searchId}
                type="search"
                value={query}
                onChange={(e) => setQuery(e.target.value)}
                autoComplete="off"
                placeholder="שם תיק, מספר, בית משפט"
              />
            </div>
          )}

          {shown.length === 0 ? (
            <EmptyState>
              אין תיק שמתאים לחיפוש הזה.{" "}
              <button type="button" className="link-button" onClick={() => setQuery("")}>
                נקו את החיפוש
              </button>
            </EmptyState>
          ) : (
            // A table, one line per case. The cards it replaces were a third of the window
            // wide and five lines tall, so a practice of forty cases was a dozen screens of
            // scrolling to find one — and every card repeated the same two controls in the same
            // place, which is what columns are for.
            <div className="table-scroll case-table-wrap">
              <table className="case-table">
                <caption className="sr-only">כל התיקים — {summary}</caption>
                <thead>
                  <tr>
                    <th scope="col">
                      <span className="sr-only">מועדף</span>
                    </th>
                    <th scope="col">תיק</th>
                    <th scope="col">בית משפט</th>
                    <th scope="col">הדיון הבא</th>
                    <th scope="col">עודכן</th>
                    <th scope="col">עדכון אוטומטי</th>
                  </tr>
                </thead>
                <tbody>
                  {shown.map((tracked) => (
                    <CaseRow
                      key={tracked.storageKey}
                      tracked={tracked}
                      hearings={hearings}
                      portalNames={portalNames}
                      syncing={busy.has(tracked.storageKey)}
                      documents={coverage[tracked.storageKey] ?? null}
                      downloading={downloading.has(tracked.storageKey)}
                      onChanged={reload}
                    />
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </>
      )}

      <CaseListManager cases={cases} onChanged={reload} />
      </div>
      </div>

      <p className="prose text-muted">
        <Link to="/how-it-works">איך התוכנה עובדת, ומה עדיין לא</Link>
      </p>
    </>
  );
}

/**
 * The next few times this lawyer is in court, across every case.
 *
 * The most asked question in the whole application, and it used to require opening a case
 * and then a tab inside it — which only works if you already know which case the answer is
 * in. A handful rather than all of them: the full list is one click away, and a landing
 * page that opens on forty hearings has buried the two that matter this week.
 *
 * Only נט המשפט's own site can answer this. A hearing that has not sat yet leaves no
 * protocol, and a protocol is all the official interface can offer.
 */
function UpcomingHearings({
  hearings,
  cases,
}: {
  hearings: PortalHearing[];
  cases: TrackedCase[];
}) {
  const upcoming = useMemo(() => {
    const now = Date.now();
    return hearings
      .filter((h) => h.startsAt !== null && new Date(h.startsAt).getTime() >= now)
      .sort((a, b) => (a.startsAt! < b.startsAt! ? -1 : 1));
  }, [hearings]);

  if (upcoming.length === 0) return null;

  // Grouped by day so the list has real structure rather than a flat run of rows.
  const byDay = new Map<string, PortalHearing[]>();
  for (const hearing of upcoming.slice(0, UPCOMING)) {
    const label = formatFullDate(new Date(hearing.startsAt!));
    const bucket = byDay.get(label);
    if (bucket) bucket.push(hearing);
    else byDay.set(label, [hearing]);
  }

  const collected = upcoming
    .map((h) => h.collectedAt)
    .sort()
    .at(-1);

  return (
    <section className="card upcoming" aria-labelledby="upcoming-heading">
      <div className="list-head">
        <h2 id="upcoming-heading">היומן שלכם</h2>
        <p className="text-muted">
          {/* Every portal-sourced record carries its own timestamp rather than inheriting
              the case's, because the two happen at different moments and can disagree. */}
          נאסף מאתר נט המשפט · <HDate value={collected} withTime />
        </p>
      </div>

      {[...byDay.entries()].map(([label, day]) => (
        <section key={label} aria-labelledby={`upcoming-${label}`}>
          <h3 id={`upcoming-${label}`} className="agenda-day">
            {label}
          </h3>
          <ul className="agenda-list">
            {day.map((hearing, index) => (
              <li key={`${hearing.caseNumber}-${index}`}>
                <UpcomingRow hearing={hearing} cases={cases} />
              </li>
            ))}
          </ul>
        </section>
      ))}

      <p className="prose">
        <Link to="/calendar">
          כל הדיונים ביומן
          {upcoming.length > UPCOMING && (
            <>
              {" — עוד "}
              <bdi className="num">{upcoming.length - UPCOMING}</bdi> קרובים
            </>
          )}
        </Link>
      </p>
    </section>
  );
}

function UpcomingRow({ hearing, cases }: { hearing: PortalHearing; cases: TrackedCase[] }) {
  const state = statusState(hearing.status);

  // A hearing for a case that is not tracked still shows — it is a real hearing — it simply
  // has nowhere to link to.
  const tracked = cases.find(
    (c) => coreNumber(c.display) === coreNumber(hearing.caseNumber),
  );

  const title = hearing.caseName ?? <CaseNo value={hearing.caseNumber} />;

  return (
    <article className={`upcoming-row ${isOff(state) ? "is-off" : ""}`}>
      <p className="upcoming-when">
        <HDate value={hearing.startsAt} withTime />
      </p>

      <p className="upcoming-what">
        {tracked ? (
          <Link to={`/cases/${encodeURIComponent(tracked.storageKey)}?tab=hearings`}>{title}</Link>
        ) : (
          title
        )}
        {hearing.court && <span className="text-muted"> · {hearing.court}</span>}
        {hearing.judge && <span className="text-muted"> · בפני {hearing.judge}</span>}
      </p>

      {/* The status word is נט המשפט's own; the pill's shape follows our reading of it, and
          colour is never the only thing carrying the difference (SC 1.4.1). */}
      <p className={`sitting-pill is-${state}`}>
        {hearing.status?.trim() || STATE_LABEL[state]}
        <span className="sr-only"> — {STATE_MEANING[state]}</span>
      </p>
    </article>
  );
}

function CaseRow({
  tracked,
  hearings,
  portalNames,
  syncing,
  documents,
  downloading,
  onChanged,
}: {
  tracked: TrackedCase;
  hearings: PortalHearing[];
  portalNames: Map<string, PortalCase>;
  syncing: boolean;
  documents: DocumentCoverage | null;
  downloading: boolean;
  onChanged: () => void;
}) {
  // The lawyer's own name for it first, then נט המשפט's, then the number. The official
  // interface has no field for a case name at all, so without the portal a list can only
  // show a number nobody recognises.
  const portal = portalNames.get(coreNumber(tracked.display));
  const title = tracked.nickname ?? portal?.caseName ?? null;
  const label = title ? `${title} — תיק ${tracked.display}` : `תיק ${tracked.display}`;

  const now = Date.now();
  const next = hearings
    .filter(
      (h) =>
        coreNumber(h.caseNumber) === coreNumber(tracked.display) &&
        h.startsAt !== null &&
        new Date(h.startsAt).getTime() >= now,
    )
    .sort((a, b) => (a.startsAt! < b.startsAt! ? -1 : 1))[0];

  return (
    <tr className={tracked.favorite ? "is-favorite" : undefined}>
      <td className="case-table-star">
        <FavoriteStar
          storageKey={tracked.storageKey}
          caseLabel={label}
          favorite={tracked.favorite ?? false}
          onChanged={onChanged}
        />
      </td>

      {/* A row header, so a screen reader moving along a row hears which case it is in. */}
      <th scope="row" className="case-table-title">
        <Link to={`/cases/${encodeURIComponent(tracked.storageKey)}`}>
          {title ? (
            <>
              {title} <span className="case-table-no">· <CaseNo value={tracked.display} /></span>
            </>
          ) : (
            <>
              תיק <CaseNo value={tracked.display} />
            </>
          )}
        </Link>
        {/*
          Said in the row, not only inside the case. A lawyer scanning the list has to be
          able to see which cases nothing could fetch and why, without opening each one —
          that is the whole difference between a list and an inventory.
        */}
        {tracked.lastSyncProblem && !syncing && (
          <span className="case-card-blocked">{tracked.lastSyncProblem}</span>
        )}
      </th>

      <td className="text-muted">{portal?.court ?? ""}</td>

      <td className="case-table-hearing">
        {next ? (
          <>
            <HDate value={next.startsAt} withTime />
            {next.sittingType && <span className="text-muted"> · {next.sittingType}</span>}
          </>
        ) : (
          // Not "no hearings": the portal may simply not have been read yet, and an empty
          // cell would say the same as a case with nothing scheduled.
          <span className="text-muted">—</span>
        )}
      </td>

      {/*
        Two different facts, side by side, and a lawyer needs both. The mark says when this
        case was last brought up to date; the switch says whether it will be again without
        being asked. A case reading "טרם עודכן" with updating switched off is not waiting
        for anything, and the row has to be able to say so.
      */}
      <td>
        <UpdateMark
          lastSyncedAt={tracked.lastSyncedAt}
          syncing={syncing}
          problem={tracked.lastSyncProblem}
          syncEnabled={tracked.syncEnabled}
          documents={documents}
          downloading={downloading}
        />
      </td>
      <td>
        <SyncSwitch
          storageKey={tracked.storageKey}
          enabled={tracked.syncEnabled}
          onChanged={onChanged}
          compact
          caseLabel={label}
        />
      </td>
    </tr>
  );
}
