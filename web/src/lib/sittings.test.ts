import { describe, expect, it } from "vitest";

import {
  dedupeHearings,
  isOff,
  matchesStatusFilter,
  placeable,
  sittingState,
  splitByToday,
  unplaceable,
} from "./sittings";
import type { PortalSitting } from "./api";

/**
 * Reading נט המשפט's status words.
 *
 * The two here — "נקבע" and "נדחה" — are the ones the live portal returned for case
 * 80001-05-26 on 22.8.2026. Getting this wrong in either direction is expensive in the
 * real world: a hearing read as live is a wasted trip to a courthouse, and one read as
 * cancelled is a missed hearing.
 */

function sitting(over: Partial<PortalSitting> = {}): PortalSitting {
  return {
    date: "14/09/2026",
    startTime: "13:00",
    finishTime: "13:30",
    sittingType: "דיון",
    status: "נקבע",
    judges: "פלוני אלמוני",
    pleaMotionNumber: null,
    postponedReason: null,
    hasProtocol: false,
    startsAt: "2026-09-14T13:00:00+03:00",
    collectedAt: "2026-08-22T15:05:10+03:00",
    ...over,
  };
}

describe("sittingState", () => {
  it("reads the two statuses the live portal actually returned", () => {
    expect(sittingState(sitting({ status: "נקבע" }))).toBe("scheduled");
    expect(sittingState(sitting({ status: "נדחה" }))).toBe("postponed");
  });

  it("treats cancelled and postponed alike as not going ahead", () => {
    expect(isOff(sittingState(sitting({ status: "בוטל" })))).toBe(true);
    expect(isOff(sittingState(sitting({ status: "נדחה" })))).toBe(true);

    expect(isOff(sittingState(sitting({ status: "נקבע" })))).toBe(false);
    expect(isOff(sittingState(sitting({ status: "התקיים" })))).toBe(false);
  });

  it("lets cancellation win when a status mentions both", () => {
    // "נדחה ובוטל" is one hearing, and the stronger fact is the one to act on.
    expect(sittingState(sitting({ status: "נדחה ובוטל" }))).toBe("cancelled");
  });

  it("does not guess at a word it does not know", () => {
    // Neutral, and the screen then shows the portal's own text rather than a status this
    // application invented for it.
    expect(sittingState(sitting({ status: "מצב חדש כלשהו" }))).toBe("unknown");
    expect(sittingState(sitting({ status: null }))).toBe("unknown");
    expect(sittingState(sitting({ status: "   " }))).toBe("unknown");

    // An unknown status must not be quietly filed as cancelled — that would hide a live
    // hearing behind a strike-through.
    expect(isOff(sittingState(sitting({ status: "מצב חדש כלשהו" })))).toBe(false);
  });
});

describe("placing sittings on a calendar", () => {
  it("keeps a sitting whose date would not parse off the grid, and does not lose it", () => {
    const unreadable = sitting({ startsAt: null, date: "לא ידוע" });
    const all = [sitting(), unreadable];

    expect(placeable(all)).toHaveLength(1);

    // Listed separately rather than dropped. A hearing on a guessed day is worse than one
    // the calendar admits it could not place.
    expect(unplaceable(all)).toEqual([unreadable]);
  });

  it("orders what it can place by time", () => {
    const later = sitting({ startsAt: "2026-09-14T13:00:00+03:00" });
    const earlier = sitting({ startsAt: "2026-09-01T13:00:00+03:00", status: "נדחה" });

    expect(placeable([later, earlier]).map((s) => s.startsAt)).toEqual([
      earlier.startsAt,
      later.startsAt,
    ]);
  });
});

describe("dedupeHearings", () => {
  const base = {
    caseNumber: "80001-05-26",
    caseName: "אלמוני נ' המשרד לבטחון פנים",
    court: "המחוזי חיפה",
    sittingType: "דיון",
    judge: "פלוני אלמוני",
    status: "נקבע",
    videoConference: null,
    startsAt: "2026-09-14T13:00:00+03:00",
    rawDate: "14/09/2026",
    rawTime: "13:00",
    collectedAt: "2026-08-24T07:40:00+03:00",
  };

  it("folds one hearing stored twice and keeps the newer collection", () => {
    // Exactly what the live store held: the same hearing written once before identities
    // were stamped and once after, so the identity-scoped merge never replaced the first.
    const folded = dedupeHearings([
      base,
      { ...base, collectedAt: "2026-08-29T11:22:00+03:00" },
    ]);

    expect(folded).toHaveLength(1);
    expect(folded[0].collectedAt).toBe("2026-08-29T11:22:00+03:00");
  });

  it("keeps two hearings that differ in any substantive field", () => {
    // A real second sitting on the same day is not a duplicate, and folding it would
    // delete an appointment from a lawyer's calendar.
    expect(
      dedupeHearings([base, { ...base, rawTime: "15:00", startsAt: "2026-09-14T15:00:00+03:00" }]),
    ).toHaveLength(2);

    expect(dedupeHearings([base, { ...base, status: "נדחה" }])).toHaveLength(2);
    expect(dedupeHearings([base, { ...base, caseNumber: "11001-01-26" }])).toHaveLength(2);
  });

  it("leaves a list with nothing to fold exactly as it was", () => {
    expect(dedupeHearings([])).toEqual([]);
    expect(dedupeHearings([base])).toEqual([base]);
  });
});

/**
 * Which hearings the calendar shows, and which it says it is not showing.
 *
 * The default hides postponed and cancelled hearings because a diary is read to find out
 * where to be. That is a filter and never a deletion — the screen counts what it is holding
 * back and says so — and these tests pin the part that would otherwise rot: that "active"
 * means "not called off", not "the word נקבע".
 */
describe("matchesStatusFilter", () => {
  it("keeps a hearing that was held — active is not the same as still to come", () => {
    // A hearing that happened is part of the record. Only the ones that were called off
    // are set aside by default.
    expect(matchesStatusFilter("התקיים", "active")).toBe(true);
    expect(matchesStatusFilter("נקבע", "active")).toBe(true);
  });

  it("sets aside only what was postponed or cancelled", () => {
    expect(matchesStatusFilter("נדחה", "active")).toBe(false);
    expect(matchesStatusFilter("בוטל", "active")).toBe(false);
    expect(matchesStatusFilter("נדחה", "off")).toBe(true);
    expect(matchesStatusFilter("נקבע", "off")).toBe(false);
  });

  it("keeps a status nobody has catalogued rather than filing it away", () => {
    // An unrecognised word is not evidence that the hearing was called off, and a calendar
    // that hides what it does not understand is how a real hearing disappears quietly.
    expect(matchesStatusFilter("מצב חדש כלשהו", "active")).toBe(true);
    expect(matchesStatusFilter(null, "active")).toBe(true);
    expect(matchesStatusFilter(undefined, "active")).toBe(true);
  });

  it("shows everything under 'all', whatever the status says", () => {
    for (const status of ["נקבע", "נדחה", "בוטל", "התקיים", null, "משהו אחר"]) {
      expect(matchesStatusFilter(status, "all")).toBe(true);
    }
  });
});

describe("splitByToday", () => {
  const at = (startsAt: string | null) => ({ startsAt });
  const now = new Date("2026-08-31T11:00:00+03:00");

  it("counts this morning's hearing as still today's business", () => {
    // The boundary is midnight, not the current moment. A hearing at 09:00 read at 11:00
    // is where the lawyer was this morning and may be again after lunch — folding it into
    // "already been" the minute it starts loses the hearing they are standing in.
    const { past, ahead } = splitByToday(
      [at("2026-08-31T09:00:00+03:00"), at("2026-08-30T23:30:00+03:00")],
      now,
    );

    expect(ahead).toHaveLength(1);
    expect(past).toHaveLength(1);
    expect(ahead[0].startsAt).toContain("2026-08-31");
  });

  it("never folds an unreadable date into the past", () => {
    // A hearing whose date would not parse is listed separately, as one the calendar could
    // not place. Behind an "already been" fold it would be neither placed nor visible.
    const { past, ahead } = splitByToday([at(null)], now);

    expect(past).toHaveLength(0);
    expect(ahead).toHaveLength(1);
  });

  it("splits nothing into nothing", () => {
    expect(splitByToday([], now)).toEqual({ past: [], ahead: [] });
  });
});
