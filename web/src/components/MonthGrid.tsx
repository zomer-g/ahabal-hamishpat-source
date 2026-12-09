import { useEffect, useRef } from "react";

import {
  DAY_NAMES_LONG,
  DAY_NAMES_SHORT,
  addDays,
  addMonths,
  dayCellLabel,
  dayKey,
  isSameDay,
  isSameMonth,
  monthGrid,
  startOfWeek,
} from "../lib/calendar";

/**
 * The month view, built as an ARIA grid.
 *
 * Keyboard model (SC 2.1.3 allows no exceptions, so this has to be complete):
 *
 *   ArrowLeft / ArrowRight  ± 1 day, direction-aware — in RTL, left advances
 *   ArrowUp / ArrowDown     ∓ 7 days
 *   Home / End              first / last day of the week
 *   PageUp / PageDown       previous / next month
 *   Shift + PageUp/PageDown previous / next year
 *   Enter / Space           open the day
 *   t                       today
 *
 * The whole grid is one tab stop with a roving tabindex, so a keyboard user tabs past a
 * month in one keystroke instead of 42.
 *
 * Hearings inside a cell are counts, not links: nesting interactive controls inside a
 * gridcell breaks the grid pattern for screen readers. Activating a cell opens the day
 * panel, and the links live there.
 *
 * Generic over what a day holds, because two different things are put on this grid: the
 * protocol-derived hearings the API gives, and the sittings collected from the portal. The
 * grid cares only how many there are per day — and, through `dotClassName`, how to mark
 * one that is not going ahead.
 */
export function MonthGrid<T>({
  anchor,
  focusedDay,
  hearingsByDay,
  onFocusDay,
  onOpenDay,
  dotClassName,
}: {
  anchor: Date;
  focusedDay: Date;
  hearingsByDay: Map<string, T[]>;
  onFocusDay: (date: Date) => void;
  onOpenDay: (date: Date) => void;
  /**
   * An extra class for one day's dot. The dot is decorative — `aria-hidden` — so whatever
   * it distinguishes must also be readable in the day panel, never only here.
   */
  dotClassName?: (item: T) => string;
}) {
  const days = monthGrid(anchor);
  const today = new Date();
  const gridRef = useRef<HTMLDivElement>(null);
  const shouldRestoreFocus = useRef(false);

  // Move the DOM focus to follow the roving tabindex, but only after a keyboard move —
  // otherwise the grid would steal focus on first render (SC 3.2.5 Change on Request).
  useEffect(() => {
    if (!shouldRestoreFocus.current) return;
    shouldRestoreFocus.current = false;
    gridRef.current
      ?.querySelector<HTMLElement>(`[data-day="${dayKey(focusedDay)}"]`)
      ?.focus();
  }, [focusedDay]);

  function move(next: Date) {
    shouldRestoreFocus.current = true;
    onFocusDay(next);
  }

  function onKeyDown(event: React.KeyboardEvent) {
    switch (event.key) {
      // RTL: the left arrow moves forward in time, which is what a Hebrew reader expects
      // from a grid that flows right to left.
      case "ArrowLeft":
        move(addDays(focusedDay, 1));
        break;
      case "ArrowRight":
        move(addDays(focusedDay, -1));
        break;
      case "ArrowDown":
        move(addDays(focusedDay, 7));
        break;
      case "ArrowUp":
        move(addDays(focusedDay, -7));
        break;
      case "Home":
        move(startOfWeek(focusedDay));
        break;
      case "End":
        move(addDays(startOfWeek(focusedDay), 6));
        break;
      case "PageUp":
        move(addMonths(focusedDay, event.shiftKey ? -12 : -1));
        break;
      case "PageDown":
        move(addMonths(focusedDay, event.shiftKey ? 12 : 1));
        break;
      case "t":
      case "T":
        move(new Date());
        break;
      case "Enter":
      case " ":
        onOpenDay(focusedDay);
        break;
      default:
        return;
    }
    event.preventDefault();
  }

  return (
    <div
      className="cal-grid"
      role="grid"
      aria-label="לוח חודשי של דיונים"
      ref={gridRef}
      onKeyDown={onKeyDown}
    >
      <div role="row" className="cal-head">
        {DAY_NAMES_SHORT.map((short, i) => (
          <div role="columnheader" key={short} className="cal-colhead">
            <abbr title={DAY_NAMES_LONG[i]}>{short}</abbr>
          </div>
        ))}
      </div>

      {Array.from({ length: 6 }, (_, week) => (
        <div role="row" key={week} className="cal-week">
          {days.slice(week * 7, week * 7 + 7).map((day) => {
            const hearings = hearingsByDay.get(dayKey(day)) ?? [];
            const isFocused = isSameDay(day, focusedDay);
            const classes = [
              "cal-cell",
              isSameMonth(day, anchor) ? "" : "is-outside",
              isSameDay(day, today) ? "is-today" : "",
              hearings.length > 0 ? "has-hearings" : "",
            ]
              .filter(Boolean)
              .join(" ");

            return (
              <div
                role="gridcell"
                key={dayKey(day)}
                data-day={dayKey(day)}
                className={classes}
                // Roving tabindex: exactly one cell is reachable by Tab.
                tabIndex={isFocused ? 0 : -1}
                aria-selected={isFocused}
                // The visible "12" means nothing on its own to a screen reader.
                aria-label={dayCellLabel(day, hearings.length)}
                onClick={() => {
                  onFocusDay(day);
                  onOpenDay(day);
                }}
              >
                <span className="cal-daynum" aria-hidden="true">
                  <bdi className="num">{day.getDate()}</bdi>
                </span>

                {isSameDay(day, today) && <span className="sr-only">היום</span>}

                {hearings.length > 0 && (
                  <span className="cal-dots" aria-hidden="true">
                    {hearings.slice(0, 3).map((h, i) => (
                      <span
                        key={i}
                        className={["cal-dot", dotClassName?.(h)].filter(Boolean).join(" ")}
                      />
                    ))}
                    {hearings.length > 3 && (
                      <span className="cal-more">
                        +<bdi className="num">{hearings.length - 3}</bdi>
                      </span>
                    )}
                  </span>
                )}
              </div>
            );
          })}
        </div>
      ))}
    </div>
  );
}
