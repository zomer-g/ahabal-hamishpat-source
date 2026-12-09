/**
 * Date helpers for the hearings calendar.
 *
 * Everything works in local time on whole-day boundaries. The Israeli week starts on
 * Sunday, which is also JavaScript's day 0, so no offset arithmetic is needed — but it is
 * stated here because it is exactly the kind of thing a later "fix" would break.
 */

export const DAY_NAMES_LONG = [
  "יום ראשון",
  "יום שני",
  "יום שלישי",
  "יום רביעי",
  "יום חמישי",
  "יום שישי",
  "שבת",
];

export const DAY_NAMES_SHORT = ["א׳", "ב׳", "ג׳", "ד׳", "ה׳", "ו׳", "ש׳"];

export function startOfDay(date: Date): Date {
  const d = new Date(date);
  d.setHours(0, 0, 0, 0);
  return d;
}

export function addDays(date: Date, days: number): Date {
  const d = new Date(date);
  d.setDate(d.getDate() + days);
  return d;
}

export function addMonths(date: Date, months: number): Date {
  const d = new Date(date);
  const day = d.getDate();

  // Shift from the 1st, then restore the day, clamping to the month's length.
  //
  // Two bugs live here and they pull in opposite directions. Setting the month directly
  // turns 31 March into 31 April, which rolls over to 1 May — "next month" silently skips
  // April, about four times a year. Pinning to the 1st fixes that but throws the day away,
  // so paging from 15 May lands on 1 June and the keyboard focus jumps. Clamping does both.
  d.setDate(1);
  d.setMonth(d.getMonth() + months);
  const lastDayOfTargetMonth = new Date(d.getFullYear(), d.getMonth() + 1, 0).getDate();
  d.setDate(Math.min(day, lastDayOfTargetMonth));

  return d;
}

export function startOfWeek(date: Date): Date {
  const d = startOfDay(date);
  return addDays(d, -d.getDay()); // Sunday
}

export function startOfMonth(date: Date): Date {
  const d = startOfDay(date);
  d.setDate(1);
  return d;
}

export function isSameDay(a: Date, b: Date): boolean {
  return (
    a.getFullYear() === b.getFullYear() &&
    a.getMonth() === b.getMonth() &&
    a.getDate() === b.getDate()
  );
}

export function isSameMonth(a: Date, b: Date): boolean {
  return a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth();
}

/** A stable yyyy-mm-dd key, built from local parts so it never shifts across a timezone. */
export function dayKey(date: Date): string {
  const month = String(date.getMonth() + 1).padStart(2, "0");
  const day = String(date.getDate()).padStart(2, "0");
  return `${date.getFullYear()}-${month}-${day}`;
}

/**
 * The six-week grid a month view renders: whole weeks, Sunday to Saturday, padded with
 * neighbouring days. Always 42 cells so the grid does not change height month to month —
 * a shifting grid moves every control under it and is disorienting when arrowing around.
 */
export function monthGrid(anchor: Date): Date[] {
  const first = startOfWeek(startOfMonth(anchor));
  return Array.from({ length: 42 }, (_, i) => addDays(first, i));
}

export function weekGrid(anchor: Date): Date[] {
  const first = startOfWeek(anchor);
  return Array.from({ length: 7 }, (_, i) => addDays(first, i));
}

const monthFormatter = new Intl.DateTimeFormat("he-IL", { month: "long", year: "numeric" });
const fullDateFormatter = new Intl.DateTimeFormat("he-IL", {
  weekday: "long",
  day: "numeric",
  month: "long",
  year: "numeric",
});
const timeFormatter = new Intl.DateTimeFormat("he-IL", { hour: "2-digit", minute: "2-digit" });

export const formatMonth = (date: Date) => monthFormatter.format(date);
export const formatFullDate = (date: Date) => fullDateFormatter.format(date);
export const formatTime = (date: Date) => timeFormatter.format(date);

/**
 * The accessible name for a day cell.
 *
 * A screen-reader user arrowing across a grid hears only this, so it has to carry the
 * full date and the hearing count — "12" alone tells them nothing about where they are.
 */
export function dayCellLabel(date: Date, hearingCount: number): string {
  const base = formatFullDate(date);
  if (hearingCount === 0) return `${base}, אין דיונים`;
  if (hearingCount === 1) return `${base}, דיון אחד`;
  return `${base}, ${hearingCount} דיונים`;
}
