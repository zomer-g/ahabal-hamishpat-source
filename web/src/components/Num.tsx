import type { ReactNode } from "react";

/**
 * Wraps a number, case number or identifier that sits inside Hebrew text.
 *
 * This is a correctness component, not a styling one. In an RTL paragraph the bidi
 * algorithm reorders runs of digits and punctuation, so "תיק 12345-05-26" can render as
 * "26-05-12345" — visually plausible, silently wrong, and legally consequential when the
 * number identifies a court file. `<bdi>` isolates the run so it keeps its own direction.
 *
 * Rule for this codebase: never interpolate a raw number into a Hebrew string. Use this.
 */
export function Num({ children }: { children: ReactNode }) {
  return <bdi className="num">{children}</bdi>;
}

/** A case number, e.g. 12345-05-26. */
export function CaseNo({ value }: { value: string }) {
  return <bdi className="num">{value}</bdi>;
}

/**
 * A date in Hebrew, with the machine-readable value exposed to assistive tech and to
 * anything that wants to sort or copy it.
 */
export function HDate({
  value,
  withTime = false,
  timeOnly = false,
}: {
  value: string | null | undefined;
  withTime?: boolean;
  /**
   * The clock time alone, for a list already grouped under its date.
   *
   * The full date stays in `dateTime`, so what is copied, sorted or read by a screen
   * reader is still the whole instant — only the drawing is shortened.
   */
  timeOnly?: boolean;
}) {
  if (!value) return <span aria-hidden="true">—</span>;

  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return <bdi className="num">{value}</bdi>;

  const formatted = new Intl.DateTimeFormat(
    "he-IL",
    timeOnly
      ? { hour: "2-digit", minute: "2-digit" }
      : {
          year: "numeric",
          month: "2-digit",
          day: "2-digit",
          ...(withTime ? { hour: "2-digit", minute: "2-digit" } : {}),
        },
  ).format(date);

  return (
    <time dateTime={value}>
      <bdi className="num">{formatted}</bdi>
    </time>
  );
}
