import { useMemo, useRef, useState } from "react";
import { Link } from "react-router-dom";

import { SOURCE_NAMES } from "../lib/sources";
import { EmptyState, LoadingState } from "../components/Feedback";
import { MonthGrid } from "../components/MonthGrid";
import { CaseNo, HDate } from "../components/Num";
import { PortalSource } from "../components/PortalSource";
import { useApi } from "../hooks/useApi";
import { coreNumber } from "../hooks/usePortalCaseNames";
import {
  addDays,
  addMonths,
  dayKey,
  formatFullDate,
  formatMonth,
  isSameDay,
  weekGrid,
} from "../lib/calendar";
import {
  STATE_LABEL,
  STATE_MEANING,
  type StatusFilter,
  dedupeHearings,
  isOff,
  matchesStatusFilter,
  splitByToday,
  statusState,
} from "../lib/sittings";
import { api, type PortalHearing, type TrackedCase } from "../lib/api";

type ViewMode = "agenda" | "week" | "month";

const VIEWS: { id: ViewMode; label: string }[] = [
  { id: "agenda", label: "סדר יום" },
  { id: "week", label: "שבוע" },
  { id: "month", label: "חודש" },
];

const FILTERS: { id: StatusFilter; label: string; empty: string }[] = [
  { id: "active", label: "דיונים פעילים", empty: "אין דיונים פעילים." },
  { id: "off", label: "שנדחו או בוטלו", empty: "אין דיונים שנדחו או בוטלו." },
  { id: "all", label: "הכל", empty: "אין דיונים." },
];

/**
 * Every hearing, in every case, on one calendar.
 *
 * "When am I next in court" is the most frequent question this application is asked and it
 * used to require opening a case and then a tab inside it — which only works if you already
 * know which case the answer is in. It is now a top-level screen.
 *
 * Only נט המשפט's own site can answer it. A hearing that has not sat yet leaves no
 * protocol behind, and a protocol is all ממשק בתי תוכנה can offer — so a calendar built
 * from the API would show the past and present an empty future as "nothing scheduled".
 */
export default function CalendarPage() {
  const { state } = useApi(() => api.portal.snapshot(), []);
  const cases = useApi(() => api.cases.list(), []);

  const [view, setView] = useState<ViewMode>("agenda");
  const [filter, setFilter] = useState<StatusFilter>("active");
  const [focusedDay, setFocusedDay] = useState(() => new Date());
  const [openDay, setOpenDay] = useState<Date | null>(null);
  const announce = useRef<HTMLParagraphElement>(null);

  // Folded before anything is drawn: the store can hold the same hearing twice, once from
  // before identities were stamped and once from after, and a lawyer reading a calendar
  // must not have to work out that two identical rows are one appointment.
  const all = useMemo(
    () => (state.status === "ready" ? dedupeHearings(state.data.hearings) : []),
    [state],
  );
  const tracked = cases.state.status === "ready" ? cases.state.data : [];

  const hearings = useMemo(
    () => all.filter((h) => matchesStatusFilter(h.status, filter)),
    [all, filter],
  );

  // What the filter is keeping off the screen. Counted from everything rather than inferred
  // from what is left, and said in words above the list: a calendar that quietly shows a
  // subset is the same failure as one that quietly shows nothing.
  const hidden = all.length - hearings.length;

  const placed = useMemo(
    () =>
      [...hearings]
        .filter((h) => h.startsAt !== null)
        .sort((a, b) => (a.startsAt! < b.startsAt! ? -1 : a.startsAt! > b.startsAt! ? 1 : 0)),
    [hearings],
  );

  // Listed rather than dropped, and never placed on the grid. A hearing on a guessed day is
  // worse than one the calendar admits it could not place: the first is wrong and looks
  // right.
  const unplaced = useMemo(() => hearings.filter((h) => h.startsAt === null), [hearings]);

  const byDay = useMemo(() => {
    const map = new Map<string, PortalHearing[]>();
    for (const hearing of placed) {
      const key = dayKey(new Date(hearing.startsAt!));
      const bucket = map.get(key);
      if (bucket) bucket.push(hearing);
      else map.set(key, [hearing]);
    }
    return map;
  }, [placed]);

  function changeView(next: ViewMode) {
    setView(next);
    setOpenDay(null);
    // A view change is a large context shift for someone who cannot see it happen.
    if (announce.current) {
      announce.current.textContent = `תצוגת ${VIEWS.find((v) => v.id === next)?.label}`;
    }
  }

  function shift(direction: -1 | 1) {
    setFocusedDay(
      view === "month" ? addMonths(focusedDay, direction) : addDays(focusedDay, 7 * direction),
    );
    setOpenDay(null);
  }

  if (state.status === "loading") return <LoadingState>טוען את היומן מהמחשב…</LoadingState>;

  return (
    <>
      <h1>יומן דיונים</h1>

      {/* The notice explains why what follows may not be current. Above the data, never
          instead of it — hiding a stale calendar replaces "possibly out of date" with
          "nothing at all". */}
      {state.status === "ready" && state.data.notice && (
        <p className="notice" role="status">
          {state.data.notice}
        </p>
      )}

      {all.length === 0 ? (
        <EmptyState>
          {state.status === "ready" && state.data.hearingsCollectedAt ? (
            <>
              {SOURCE_NAMES.portal} לא הציג דיונים בטווח שנבדק.{" "}
              <PortalSource at={state.data.hearingsCollectedAt} />
            </>
          ) : (
            <>
              רשימת הדיונים נאספת מ{SOURCE_NAMES.portal} וטרם נאספה. היא נאספת בסיום סנכרון
              של תיק. <Link to="/how-it-works">למה</Link>
            </>
          )}
        </EmptyState>
      ) : (
        <>
          <p className="prose">
            כל הדיונים בכל התיקים שלכם, כפי ש{SOURCE_NAMES.portal} מציג אותם.{" "}
            {SOURCE_NAMES.api} אינו מחזיר דיונים כלל, ולכן זהו המקור היחיד — וכל רשומה נושאת
            את מועד האיסוף שלה.
          </p>

          <div className="cal-toolbar">
            {view !== "agenda" && (
              <div className="cal-nav">
                <button type="button" className="btn-secondary" onClick={() => shift(-1)}>
                  {/* Never a bare arrow: SC 2.4.9 wants the purpose from the name alone. */}
                  {view === "month" ? "החודש הקודם" : "השבוע הקודם"}
                </button>
                <button
                  type="button"
                  className="btn-secondary"
                  onClick={() => {
                    setFocusedDay(new Date());
                    setOpenDay(null);
                  }}
                >
                  היום
                </button>
                <button type="button" className="btn-secondary" onClick={() => shift(1)}>
                  {view === "month" ? "החודש הבא" : "השבוע הבא"}
                </button>
              </div>
            )}

            {view !== "agenda" && (
              <h2 className="cal-period" aria-live="polite">
                {formatMonth(focusedDay)}
              </h2>
            )}

            {/* Labelled in words, not only by aria: two groups of pill buttons side by side
                read as one row of six, and which three do what is not guessable. */}
            <div className="cal-views" role="group" aria-label="תצוגת יומן">
              <span className="cal-views-label" aria-hidden="true">תצוגה</span>
              {VIEWS.map((v) => (
                <button
                  key={v.id}
                  type="button"
                  className={v.id === view ? "btn-primary" : "btn-secondary"}
                  aria-pressed={v.id === view}
                  onClick={() => changeView(v.id)}
                >
                  {v.label}
                </button>
              ))}
            </div>

            <div className="cal-views" role="group" aria-label="אילו דיונים להציג">
              <span className="cal-views-label" aria-hidden="true">מציג</span>
              {FILTERS.map((f) => (
                <button
                  key={f.id}
                  type="button"
                  className={f.id === filter ? "btn-primary" : "btn-secondary"}
                  aria-pressed={f.id === filter}
                  onClick={() => {
                    setFilter(f.id);
                    setOpenDay(null);
                    if (announce.current) announce.current.textContent = `מציג ${f.label}`;
                  }}
                >
                  {f.label}
                </button>
              ))}
            </div>
          </div>

          <p ref={announce} role="status" aria-live="polite" className="sr-only" />

          {/* Said out loud, every time. The reader is looking at a court diary, and one that
              is showing part of itself has to say so where the missing part would have
              been — not in a control's pressed state, which nobody re-reads. */}
          {hidden > 0 && (
            <p className="cal-hidden" role="status">
              {filter === "active"
                ? `${hidden} דיונים שנדחו או בוטלו אינם מוצגים.`
                : `${hidden} דיונים פעילים אינם מוצגים.`}{" "}
              <button
                type="button"
                className="link-button"
                onClick={() => setFilter("all")}
              >
                הצגת הכל
              </button>
            </p>
          )}

          <Legend />

          {hearings.length === 0 && (
            <EmptyState>{FILTERS.find((f) => f.id === filter)?.empty}</EmptyState>
          )}

          {view === "agenda" && hearings.length > 0 && (
            <Agenda hearings={placed} cases={tracked} />
          )}

          {view === "week" && <WeekView anchor={focusedDay} byDay={byDay} cases={tracked} />}

          {view === "month" && (
            <>
              <MonthGrid<PortalHearing>
                anchor={focusedDay}
                focusedDay={focusedDay}
                hearingsByDay={byDay}
                onFocusDay={setFocusedDay}
                onOpenDay={setOpenDay}
                // Decorative only. The same distinction is carried in words by the status
                // pill on every card in the day panel below (SC 1.4.1).
                dotClassName={(h) => (isOff(statusState(h.status)) ? "is-off" : "")}
              />

              {openDay && (
                <section className="cal-daypanel" aria-label={formatFullDate(openDay)}>
                  <h3>{formatFullDate(openDay)}</h3>
                  {(byDay.get(dayKey(openDay)) ?? []).length === 0 ? (
                    <p className="text-muted">אין דיונים ביום זה.</p>
                  ) : (
                    <ul className="agenda-list">
                      {(byDay.get(dayKey(openDay)) ?? []).map((hearing, i) => (
                        <li key={`${hearing.caseNumber}-${hearing.rawDate}-${i}`}>
                          <HearingCard hearing={hearing} cases={tracked} />
                        </li>
                      ))}
                    </ul>
                  )}
                </section>
              )}
            </>
          )}

          {unplaced.length > 0 && (
            <section className="cal-daypanel" aria-labelledby="hearings-unplaced">
              <h3 id="hearings-unplaced">דיונים שלא ניתן היה למקם בלוח</h3>
              <p className="prose text-muted">
                {SOURCE_NAMES.portal} החזיר עבורם תאריך שלא נקרא כתאריך. הם מוצגים כאן
                כלשונם, ולא הוצבו ביום משוער.
              </p>
              <ul className="agenda-list">
                {unplaced.map((hearing, i) => (
                  <li key={`${hearing.caseNumber}-unplaced-${i}`}>
                    <HearingCard hearing={hearing} cases={tracked} />
                  </li>
                ))}
              </ul>
            </section>
          )}
        </>
      )}
    </>
  );
}

/**
 * What the marks mean, in words.
 *
 * Shown always rather than on hover: a legend a keyboard or screen-reader user cannot reach
 * is a legend that does not exist, and the month grid's dots are meaningless without it.
 */
function Legend() {
  return (
    <ul className="cal-legend">
      <li>
        <span className="cal-dot" aria-hidden="true" /> דיון פעיל — נקבע או התקיים
      </li>
      <li>
        <span className="cal-dot is-off" aria-hidden="true" /> דיון שבוטל או נדחה
      </li>
    </ul>
  );
}

/**
 * The agenda: one line per hearing, and the past folded away.
 *
 * It was a stack of full cards running from the earliest hearing on record, so a practice
 * with a year behind it opened this screen onto last January and had to scroll through it
 * to reach the question it came with — when am I next in court. Two changes, and neither of
 * them hides anything: a hearing is one dense row instead of a card five lines tall, and the
 * hearings that have already been are behind a control that says how many there are.
 *
 * Nothing is dropped and nothing is summarised away. Every field the card carried is still
 * on the row; it is laid out along it rather than down it.
 */
function Agenda({ hearings, cases }: { hearings: PortalHearing[]; cases: TrackedCase[] }) {
  const [showPast, setShowPast] = useState(false);

  if (hearings.length === 0) return <EmptyState>אין דיונים עם תאריך שניתן לקרוא.</EmptyState>;

  const { past, ahead } = splitByToday(hearings, new Date());

  return (
    <div className="agenda">
      {past.length > 0 && (
        <div className="agenda-past">
          <button
            type="button"
            className="btn-secondary"
            aria-expanded={showPast}
            onClick={() => setShowPast((open) => !open)}
          >
            {showPast ? "הסתרת דיונים שכבר היו" : `הצגת ${past.length} דיונים שכבר היו`}
          </button>
        </div>
      )}

      {showPast && <Days hearings={past} cases={cases} />}

      {ahead.length === 0 ? (
        <EmptyState>
          אין דיונים שנקבעו מהיום ואילך.
          {past.length > 0 && ` ${past.length} דיונים שכבר היו נמצאים למעלה.`}
        </EmptyState>
      ) : (
        <Days hearings={ahead} cases={cases} />
      )}
    </div>
  );
}

/** Hearings grouped under the day they sit on. */
function Days({ hearings, cases }: { hearings: PortalHearing[]; cases: TrackedCase[] }) {
  const byDay = new Map<string, PortalHearing[]>();
  for (const hearing of hearings) {
    const label = formatFullDate(new Date(hearing.startsAt!));
    const bucket = byDay.get(label);
    if (bucket) bucket.push(hearing);
    else byDay.set(label, [hearing]);
  }

  const today = formatFullDate(new Date());

  return (
    <>
      {[...byDay.entries()].map(([label, day]) => (
        <section key={label} aria-labelledby={`hearing-day-${label}`}>
          <h3 id={`hearing-day-${label}`} className="agenda-day">
            {label}
            {label === today && <span className="agenda-today"> · היום</span>}
          </h3>
          <ul className="agenda-rows">
            {day.map((hearing, i) => (
              <li key={`${hearing.caseNumber}-${i}`}>
                <HearingRow hearing={hearing} cases={cases} />
              </li>
            ))}
          </ul>
        </section>
      ))}
    </>
  );
}

/**
 * One hearing on one line.
 *
 * The same facts as <see cref="HearingCard"/> — time, status, case, court, judge, whether it
 * sits by video, and when this was read off נט המשפט — laid out across the line instead of
 * down five of them. The status keeps its pill and the struck-through time: a hearing that
 * is not happening has to be distinguishable at a glance from one that is, and compactness
 * is not a reason to let colour carry that alone (SC 1.4.1).
 */
function HearingRow({ hearing, cases }: { hearing: PortalHearing; cases: TrackedCase[] }) {
  const state = statusState(hearing.status);
  const dropped = isOff(state);

  const tracked = cases.find(
    (c) => coreNumber(c.display) === coreNumber(hearing.caseNumber),
  );

  const title = hearing.caseName ?? <CaseNo value={hearing.caseNumber} />;

  return (
    // Spans, not paragraphs. SC 1.4.8 asks for 1.5× line spacing between paragraphs, and
    // the rule applies here through `p + p` — which is right for prose and wrong for four
    // data fields laid out in a grid, where it added 22px above each and made the compact
    // row nearly as tall as the card it replaced. These are values, not paragraphs.
    <article className={`agenda-row ${dropped ? "is-off" : ""}`}>
      <span className="agenda-row-time">
        <HDate value={hearing.startsAt!} timeOnly />
      </span>

      <span className={`sitting-pill is-${state}`}>
        {hearing.status?.trim() || STATE_LABEL[state]}
        <span className="sr-only"> — {STATE_MEANING[state]}</span>
      </span>

      <span className="agenda-row-title">
        {tracked ? (
          <Link to={`/cases/${encodeURIComponent(tracked.storageKey)}`}>{title}</Link>
        ) : (
          title
        )}
        {hearing.sittingType && <span className="text-muted"> · {hearing.sittingType}</span>}
      </span>

      {/* Secondary, and on its own line rather than truncated: a court or a judge that has
          to be guessed at from three words is not worth the space it saves. */}
      <span className="agenda-row-meta">
        <CaseNo value={hearing.caseNumber} />
        {hearing.court && <> · {hearing.court}</>}
        {hearing.judge && <> · בפני {hearing.judge}</>}
        {hearing.videoConference && <> · היוועדות חזותית</>}
      </span>

      <PortalSource at={hearing.collectedAt} compact />
    </article>
  );
}

function WeekView({
  anchor,
  byDay,
  cases,
}: {
  anchor: Date;
  byDay: Map<string, PortalHearing[]>;
  cases: TrackedCase[];
}) {
  const days = weekGrid(anchor);
  const today = new Date();

  return (
    <div className="cal-week-view">
      {days.map((day) => {
        const hearings = byDay.get(dayKey(day)) ?? [];
        return (
          <section
            key={dayKey(day)}
            className={isSameDay(day, today) ? "cal-daycol is-today" : "cal-daycol"}
            aria-label={formatFullDate(day)}
          >
            <h3>{formatFullDate(day)}</h3>
            {hearings.length === 0 ? (
              <p className="text-muted">אין דיונים</p>
            ) : (
              <ul className="agenda-list">
                {hearings.map((hearing, i) => (
                  <li key={`${hearing.caseNumber}-${i}`}>
                    <HearingCard hearing={hearing} cases={cases} />
                  </li>
                ))}
              </ul>
            )}
          </section>
        );
      })}
    </div>
  );
}

function HearingCard({ hearing, cases }: { hearing: PortalHearing; cases: TrackedCase[] }) {
  const state = statusState(hearing.status);
  const dropped = isOff(state);

  // The tracked case this hearing belongs to, so the card can link into it. A hearing for a
  // case that is not tracked still shows — it is a real hearing — it simply has nowhere to
  // link to.
  const tracked = cases.find(
    (c) => coreNumber(c.display) === coreNumber(hearing.caseNumber),
  );

  return (
    <article className={`sitting ${dropped ? "is-off" : ""}`}>
      <header className="sitting-head">
        <p className="sitting-time">
          {hearing.startsAt ? (
            <HDate value={hearing.startsAt} withTime />
          ) : (
            // The portal's own text, when its date would not parse.
            <bdi className="num">
              {hearing.rawDate} {hearing.rawTime}
            </bdi>
          )}
        </p>

        {/* The status word is the portal's own; the pill's shape follows our reading of it.
            Colour is never the only carrier of the distinction (SC 1.4.1). */}
        <p className={`sitting-pill is-${state}`}>
          {hearing.status?.trim() || STATE_LABEL[state]}
          <span className="sr-only"> — {STATE_MEANING[state]}</span>
        </p>
      </header>

      <p className="sitting-title">
        {tracked ? (
          <Link to={`/cases/${encodeURIComponent(tracked.storageKey)}`}>
            {hearing.caseName ?? <CaseNo value={hearing.caseNumber} />}
          </Link>
        ) : (
          (hearing.caseName ?? <CaseNo value={hearing.caseNumber} />)
        )}
        {hearing.sittingType && <span className="text-muted"> · {hearing.sittingType}</span>}
      </p>

      <dl className="sitting-meta">
        <dt>תיק</dt>
        <dd>
          <CaseNo value={hearing.caseNumber} />
        </dd>
        {hearing.court && (
          <>
            <dt>בית משפט</dt>
            <dd>{hearing.court}</dd>
          </>
        )}
        {hearing.judge && (
          <>
            <dt>בפני</dt>
            <dd>{hearing.judge}</dd>
          </>
        )}
        {hearing.videoConference && (
          <>
            <dt>היוועדות חזותית</dt>
            <dd>{hearing.videoConference}</dd>
          </>
        )}
      </dl>

      <PortalSource at={hearing.collectedAt} compact />
    </article>
  );
}
