import { useId, useMemo, useRef, useState } from "react";

import { SOURCE_NAMES, sourceWith } from "../lib/sources";
import { EmptyState } from "./Feedback";
import { MonthGrid } from "./MonthGrid";
import { PortalSource } from "./PortalSource";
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
  isOff,
  placeable,
  sittingKey,
  sittingState,
  unplaceable,
  type SittingState,
} from "../lib/sittings";
import type { PortalSitting } from "../lib/api";

type ViewMode = "agenda" | "week" | "month";

const VIEWS: { id: ViewMode; label: string }[] = [
  { id: "agenda", label: "סדר יום" },
  { id: "week", label: "שבוע" },
  { id: "month", label: "חודש" },
];

/**
 * The case's sittings, as a calendar.
 *
 * Agenda is the default view rather than the month grid, and that is a decision about this
 * data rather than a preference. A case holds a handful of sittings spread over months, so
 * a month grid opens on a page that is almost entirely empty and usually does not contain
 * the next hearing at all. The agenda answers "when am I next in court" in one screen; the
 * grid answers "where does this sit in the month", which is the second question.
 *
 * Everything here is the portal's own text. The status word is printed as נט המשפט wrote
 * it; the only thing this file decides is whether that word means the hearing is still
 * going ahead — which drives the styling, the grouping and the count, never the label.
 */
export function SittingsCalendar({ sittings }: { sittings: PortalSitting[] }) {
  const [view, setView] = useState<ViewMode>("agenda");
  const [focusedDay, setFocusedDay] = useState(() => anchorFor(sittings));
  const [openDay, setOpenDay] = useState<Date | null>(null);
  const announce = useRef<HTMLParagraphElement>(null);

  const placed = useMemo(() => placeable(sittings), [sittings]);
  const unplaced = useMemo(() => unplaceable(sittings), [sittings]);

  const byDay = useMemo(() => {
    const map = new Map<string, PortalSitting[]>();
    for (const sitting of placed) {
      const key = dayKey(new Date(sitting.startsAt!));
      const bucket = map.get(key);
      if (bucket) bucket.push(sitting);
      else map.set(key, [sitting]);
    }
    return map;
  }, [placed]);

  const live = placed.filter((s) => !isOff(sittingState(s))).length;
  const off = placed.length - live;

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

  return (
    <>
      {/* Said before the calendar, not inside it: the count of hearings that are no longer
          going ahead is the first thing that changes how the rest is read. */}
      <p className="prose">
        {/* Hebrew counts one differently from many, and "1 דיונים" on the first line of a
            case file reads as a machine talking. */}
        {live === 0
          ? "אין דיונים פעילים בתיק"
          : live === 1
            ? "דיון פעיל אחד בתיק"
            : `${live} דיונים פעילים בתיק`}
        {off > 0 &&
          (off === 1 ? ", ובנוסף אחד שבוטל או נדחה" : `, ובנוסף ${off} שבוטלו או נדחו`)}
        . כל הדיונים — שהתקיימו ושנקבעו — מגיעים מ{SOURCE_NAMES.portal};{" "}
        {sourceWith("ל", "api")} אין פעולה שמחזירה אותם.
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
          <h3 className="cal-period" aria-live="polite">
            {formatMonth(focusedDay)}
          </h3>
        )}

        <div className="cal-views" role="group" aria-label="תצוגת יומן דיונים">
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
      </div>

      <p ref={announce} role="status" aria-live="polite" className="sr-only" />

      <Legend />

      {view === "agenda" && <Agenda sittings={placed} />}

      {view === "week" && <WeekView anchor={focusedDay} byDay={byDay} />}

      {view === "month" && (
        <>
          <MonthGrid<PortalSitting>
            anchor={focusedDay}
            focusedDay={focusedDay}
            hearingsByDay={byDay}
            onFocusDay={setFocusedDay}
            onOpenDay={(day) => setOpenDay(day)}
            // Decorative only. The same distinction is carried in words by the pill on
            // every card in the day panel below (SC 1.4.1).
            dotClassName={(s) => (isOff(sittingState(s)) ? "is-off" : "")}
          />

          <DayPanel day={openDay} sittings={openDay ? (byDay.get(dayKey(openDay)) ?? []) : []} />
        </>
      )}

      {unplaced.length > 0 && <Unplaced sittings={unplaced} />}
    </>
  );
}

/**
 * The month the grid opens on.
 *
 * The current month, which is the obvious choice, is usually the wrong one: a case holds a
 * handful of hearings spread over many months, and today's is very often empty — so the
 * grid opens on a blank page and the user has to page around to find out when anything is.
 * The next hearing that is still going ahead is what they came to see; failing that, the
 * most recent one, which is where the case's history ends.
 */
function anchorFor(sittings: PortalSitting[]): Date {
  const placed = placeable(sittings);
  if (placed.length === 0) return new Date();

  const now = Date.now();
  const next = placed.find(
    (s) => !isOff(sittingState(s)) && new Date(s.startsAt!).getTime() >= now,
  );

  return new Date((next ?? placed[placed.length - 1]).startsAt!);
}

/**
 * What the marks mean, in words.
 *
 * Shown always rather than on hover: a legend a keyboard or screen-reader user cannot
 * reach is a legend that does not exist, and the month grid's dots are meaningless
 * without it.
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

function Agenda({ sittings }: { sittings: PortalSitting[] }) {
  if (sittings.length === 0) {
    return <EmptyState>נט המשפט לא הציג דיונים בתיק הזה.</EmptyState>;
  }

  // Grouped by day so the list has real structure rather than a flat run of rows.
  const byDay = new Map<string, PortalSitting[]>();
  for (const sitting of sittings) {
    const label = formatFullDate(new Date(sitting.startsAt!));
    const bucket = byDay.get(label);
    if (bucket) bucket.push(sitting);
    else byDay.set(label, [sitting]);
  }

  return (
    <div className="agenda">
      {[...byDay.entries()].map(([label, day]) => (
        <section key={label} aria-labelledby={`sitting-day-${label}`}>
          <h3 id={`sitting-day-${label}`} className="agenda-day">
            {label}
          </h3>
          <ul className="agenda-list">
            {day.map((sitting, i) => (
              <li key={sittingKey(sitting, i)}>
                <SittingCard sitting={sitting} />
              </li>
            ))}
          </ul>
        </section>
      ))}
    </div>
  );
}

function WeekView({
  anchor,
  byDay,
}: {
  anchor: Date;
  byDay: Map<string, PortalSitting[]>;
}) {
  const days = weekGrid(anchor);
  const today = new Date();

  return (
    <div className="cal-week-view">
      {days.map((day) => {
        const sittings = byDay.get(dayKey(day)) ?? [];
        return (
          <section
            key={dayKey(day)}
            className={isSameDay(day, today) ? "cal-daycol is-today" : "cal-daycol"}
            aria-label={formatFullDate(day)}
          >
            <h3>{formatFullDate(day)}</h3>
            {sittings.length === 0 ? (
              <p className="text-muted">אין דיונים</p>
            ) : (
              <ul className="agenda-list">
                {sittings.map((sitting, i) => (
                  <li key={sittingKey(sitting, i)}>
                    <SittingCard sitting={sitting} />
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

/** The day a month cell was activated, opened underneath the grid. */
function DayPanel({ day, sittings }: { day: Date | null; sittings: PortalSitting[] }) {
  if (!day) return null;

  return (
    <section className="cal-daypanel" aria-label={formatFullDate(day)}>
      <h3>{formatFullDate(day)}</h3>
      {sittings.length === 0 ? (
        <p className="text-muted">אין דיונים ביום זה.</p>
      ) : (
        <ul className="agenda-list">
          {sittings.map((sitting, i) => (
            <li key={sittingKey(sitting, i)}>
              <SittingCard sitting={sitting} />
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

/**
 * Sittings the portal gave a date this application could not read.
 *
 * Listed rather than dropped, and never placed on the grid. A hearing on a guessed day is
 * worse than one the calendar admits it could not place — the first is wrong and looks
 * right.
 */
function Unplaced({ sittings }: { sittings: PortalSitting[] }) {
  const headingId = useId();
  return (
    <section className="cal-daypanel" aria-labelledby={headingId}>
      <h3 id={headingId}>דיונים שלא ניתן היה למקם בלוח</h3>
      <p className="prose text-muted">
        נט המשפט החזיר עבורם תאריך שלא נקרא כתאריך. הם מוצגים כאן כלשונם, ולא הוצבו ביום
        משוער.
      </p>
      <ul className="agenda-list">
        {sittings.map((sitting, i) => (
          <li key={sittingKey(sitting, i)}>
            <SittingCard sitting={sitting} />
          </li>
        ))}
      </ul>
    </section>
  );
}

function SittingCard({ sitting }: { sitting: PortalSitting }) {
  const state = sittingState(sitting);
  const dropped = isOff(state);

  return (
    <article className={`sitting ${dropped ? "is-off" : ""}`}>
      <header className="sitting-head">
        <p className="sitting-time">
          {sitting.startsAt ? (
            <time dateTime={sitting.startsAt}>
              <bdi className="num">{sitting.startTime ?? sitting.date}</bdi>
            </time>
          ) : (
            // The portal's own text, when its date would not parse.
            <bdi className="num">
              {sitting.date} {sitting.startTime}
            </bdi>
          )}
          {sitting.finishTime && (
            <span className="text-muted">
              {" – "}
              <bdi className="num">{sitting.finishTime}</bdi>
            </span>
          )}
        </p>

        <StatePill state={state} status={sitting.status} />
      </header>

      <p className="sitting-title">
        {sitting.sittingType?.trim() || "דיון"}
        {sitting.judges && <span className="text-muted"> · בפני {sitting.judges}</span>}
      </p>

      {(sitting.postponedReason || sitting.pleaMotionNumber || sitting.hasProtocol) && (
        <dl className="sitting-meta">
          {sitting.postponedReason && (
            <>
              <dt>סיבה</dt>
              <dd>{sitting.postponedReason}</dd>
            </>
          )}
          {sitting.pleaMotionNumber && (
            <>
              <dt>בבקשה</dt>
              <dd>
                <bdi className="num">{sitting.pleaMotionNumber}</bdi>
              </dd>
            </>
          )}
          {sitting.hasProtocol && (
            <>
              <dt>פרוטוקול</dt>
              <dd>קיים</dd>
            </>
          )}
        </dl>
      )}

      <PortalSource at={sitting.collectedAt} compact />
    </article>
  );
}

/**
 * The status, as נט המשפט wrote it.
 *
 * The pill's shape and colour follow our reading of that word, but the word itself is the
 * portal's. Substituting our own vocabulary would put text on screen that the lawyer
 * cannot find anywhere in נט המשפט when they go to check it.
 */
function StatePill({ state, status }: { state: SittingState; status: string | null }) {
  const text = status?.trim() || STATE_LABEL[state];

  return (
    <p className={`sitting-pill is-${state}`}>
      {text}
      {/* Colour is never the only carrier (SC 1.4.1); the pill's own text usually says it,
          and this makes the meaning explicit for a status word we did not recognise. */}
      <span className="sr-only"> — {STATE_MEANING[state]}</span>
    </p>
  );
}
