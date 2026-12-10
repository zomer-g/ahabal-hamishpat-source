import type { TrackedCase } from "./api";

/** A case number's year on one scale: "26" and "2026" are the same year. */
function fullYear(year: number | null): number {
  if (year === null) return 0;
  return year < 100 ? 2000 + year : year;
}

/**
 * Newest case first, by its number: year, then month, then the running number.
 *
 * The store keeps cases in the order they were added, and a scan adds them in the order נט
 * המשפט lists them — oldest first. A list of 180 cases opened on a case from 2004 and ended on
 * the one filed last week, which is the reverse of what a lawyer looks for. The same order the
 * server uses to choose which twenty keep updating by themselves, so the cases it kept on and
 * the cases at the top of the list are the same ones.
 *
 * A case with no readable number sorts last rather than first: nothing is known about how
 * recent it is.
 */
export function newestFirst(a: TrackedCase, b: TrackedCase): number {
  return (
    fullYear(b.year) - fullYear(a.year) ||
    (b.month ?? 0) - (a.month ?? 0) ||
    (b.number ?? 0) - (a.number ?? 0)
  );
}
