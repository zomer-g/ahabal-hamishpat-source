import { describe, expect, it } from "vitest";

import type { TrackedCase } from "./api";
import { newestFirst } from "./caseOrder";

function tracked(display: string, number: number | null, month: number | null, year: number | null): TrackedCase {
  return {
    storageKey: display,
    display,
    nickname: null,
    number,
    month,
    year,
    caseId: null,
    addedAt: "2026-09-13T09:00:00+03:00",
    lastSyncedAt: null,
    lastSyncProblem: null,
    syncEnabled: false,
  } as TrackedCase;
}

describe("newestFirst", () => {
  it("puts the newest case on top, where the portal's order put the oldest", () => {
    const listed = [
      tracked("1234-05-04", 1234, 5, 4),
      tracked("555-11-19", 555, 11, 2019),
      tracked("88-02-26", 88, 2, 26),
      tracked("99-02-26", 99, 2, 26),
      tracked("7-12-25", 7, 12, 25),
    ];

    expect([...listed].sort(newestFirst).map((c) => c.display)).toEqual([
      "99-02-26",
      "88-02-26",
      "7-12-25",
      "555-11-19",
      "1234-05-04",
    ]);
  });

  it("reads a two-digit year and a four-digit year on one scale", () => {
    const listed = [tracked("1-01-2025", 1, 1, 2025), tracked("1-01-26", 1, 1, 26)];

    expect([...listed].sort(newestFirst)[0].display).toBe("1-01-26");
  });

  it("sorts a case with no readable number last", () => {
    const listed = [tracked("?", null, null, null), tracked("1-01-10", 1, 1, 10)];

    expect([...listed].sort(newestFirst).map((c) => c.display)).toEqual(["1-01-10", "?"]);
  });
});
