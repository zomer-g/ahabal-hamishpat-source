import type { PortalHearing, PortalSitting } from "./api";

/**
 * What a sitting's status means for the calendar.
 *
 * A lawyer reading a case file needs one distinction before any other: is this hearing
 * still happening. A list that prints "נקבע" and "נדחה" in identical rows makes the reader
 * do that work themselves, on every row, from a word at the end of a line — and a hearing
 * mistaken for live is a wasted trip to a courthouse, while one mistaken for cancelled is
 * a missed one.
 */
export type SittingState = "scheduled" | "held" | "postponed" | "cancelled" | "unknown";

/**
 * Read from the portal's own status text, in this order.
 *
 * Cancellation is tested before postponement because a status can mention both, and the
 * stronger fact governs. Nothing here invents a status: a word we do not recognise leaves
 * the sitting `unknown`, which the screen renders neutrally and labels with the portal's
 * text verbatim rather than with a guess.
 */
const RULES: { state: SittingState; needles: string[] }[] = [
  { state: "cancelled", needles: ["בוטל", "מבוטל", "ביטול"] },
  { state: "postponed", needles: ["נדחה", "נדחת", "דחיי", "דחייה"] },
  { state: "held", needles: ["התקיים", "הסתיים", "נסתיים", "הושלם", "בוצע"] },
  { state: "scheduled", needles: ["נקבע", "קבוע", "ממתין"] },
];

/**
 * Reads a status word, whichever screen printed it.
 *
 * Both the case's sittings list and the account-wide hearings report carry נט המשפט's own
 * status text in the same vocabulary, and a hearing that reads as cancelled on one screen
 * has to read as cancelled on the other. One reader, so they cannot drift apart.
 */
export function statusState(status: string | null | undefined): SittingState {
  const text = status?.trim();
  if (!text) return "unknown";

  for (const rule of RULES) {
    if (rule.needles.some((needle) => text.includes(needle))) return rule.state;
  }

  return "unknown";
}

export function sittingState(sitting: PortalSitting): SittingState {
  return statusState(sitting.status);
}

/** Whether this sitting is not going to happen as listed. */
export function isOff(state: SittingState): boolean {
  return state === "cancelled" || state === "postponed";
}

/**
 * The fallback wording, used only when the portal gave no status at all.
 *
 * Where it did, its own words are shown instead — the portal is the authority on what it
 * called something, and translating "נקבע" into our own vocabulary would put a word on
 * screen that appears nowhere in נט המשפט.
 */
export const STATE_LABEL: Record<SittingState, string> = {
  scheduled: "נקבע",
  held: "התקיים",
  postponed: "נדחה",
  cancelled: "בוטל",
  unknown: "סטטוס לא ידוע",
};

/** What a screen reader hears in place of the status pill's colour. */
export const STATE_MEANING: Record<SittingState, string> = {
  scheduled: "דיון שנקבע",
  held: "דיון שהתקיים",
  postponed: "דיון שנדחה ואינו מתקיים במועד זה",
  cancelled: "דיון שבוטל",
  unknown: "דיון שסטטוסו לא זוהה",
};

/**
 * Which hearings a calendar is showing.
 *
 * The default is "active", because a calendar is read to find out where to be and a hearing
 * that was postponed or cancelled is not that. Mixed in among the rest it makes the reader
 * check a status word on every line — and the line they misread is a wasted trip to a
 * courthouse or a missed one.
 *
 * It is a filter, never a deletion: the screen states how many hearings it is not showing,
 * and one press brings them back.
 */
export type StatusFilter = "active" | "off" | "all";

export function matchesStatusFilter(
  status: string | null | undefined,
  filter: StatusFilter,
): boolean {
  if (filter === "all") return true;
  const off = isOff(statusState(status));
  return filter === "off" ? off : !off;
}

/**
 * Splits hearings into what has already been and what is still to come.
 *
 * The boundary is the start of today, not this moment. A hearing at 09:00 is still today's
 * business at 11:00 — it is where the reader was this morning and may be again after
 * lunch — and dropping it into the past the minute it starts is how a screen loses the
 * hearing its reader is standing in.
 */
export function splitByToday<T extends { startsAt: string | null }>(
  hearings: T[],
  now: Date,
): { past: T[]; ahead: T[] } {
  const midnight = new Date(now);
  midnight.setHours(0, 0, 0, 0);

  const past: T[] = [];
  const ahead: T[] = [];

  for (const hearing of hearings) {
    // An unreadable date is not a past date. It belongs with the list the calendar keeps
    // separately for hearings it could not place, and never behind a "already been" fold.
    if (hearing.startsAt === null) ahead.push(hearing);
    else if (new Date(hearing.startsAt) < midnight) past.push(hearing);
    else ahead.push(hearing);
  }

  return { past, ahead };
}

/**
 * The sittings that can be placed on a calendar, in time order.
 *
 * A sitting whose date would not parse stays out rather than being placed on a guessed
 * day. Its own text is shown separately — a hearing on the wrong date is worse than one
 * the screen admits it could not place.
 */
export function placeable(sittings: PortalSitting[]): PortalSitting[] {
  return [...sittings]
    .filter((s) => s.startsAt !== null)
    .sort((a, b) => (a.startsAt! < b.startsAt! ? -1 : a.startsAt! > b.startsAt! ? 1 : 0));
}

export function unplaceable(sittings: PortalSitting[]): PortalSitting[] {
  return sittings.filter((s) => s.startsAt === null);
}

/** A stable identity for a sitting, which the portal does not give one. */
export function sittingKey(sitting: PortalSitting, index: number): string {
  return `${sitting.startsAt ?? sitting.date}-${sitting.startTime ?? ""}-${index}`;
}

/**
 * Collapses hearings the store holds more than one copy of.
 *
 * The stored hearings are scoped per identity: a collection made as one identity replaces
 * only that identity's records, so that switching identity cannot erase the rest of a
 * practice. Records written before identities were understood carry no identity at all,
 * and nothing scoped ever replaces them — so the same hearing, re-collected under an
 * identity, is stored a second time and the calendar lists it twice. Identical judge,
 * court, case, date and status; only the collection timestamp differs.
 *
 * Folded on an exact match of every substantive field, which is the same rule the case
 * timeline uses: two records are one record only when nothing about them differs. The
 * survivor is the most recently collected, because that is the one whose timestamp
 * honestly describes when נט המשפט last said this.
 *
 * Deliberately not a fix in the store. Deleting a record because a newer one resembles it
 * is how a real second hearing on the same day disappears; this only decides what to draw.
 */
export function dedupeHearings(hearings: PortalHearing[]): PortalHearing[] {
  const byIdentity = new Map<string, PortalHearing>();

  for (const hearing of hearings) {
    const key = JSON.stringify([
      hearing.caseNumber,
      hearing.caseName,
      hearing.court,
      hearing.sittingType,
      hearing.judge,
      hearing.status,
      hearing.videoConference,
      hearing.startsAt,
      hearing.rawDate,
      hearing.rawTime,
    ]);

    const seen = byIdentity.get(key);
    if (!seen || hearing.collectedAt > seen.collectedAt) byIdentity.set(key, hearing);
  }

  return [...byIdentity.values()];
}
