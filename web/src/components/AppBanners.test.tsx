import { render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { AppBanners } from "./AppBanners";
import type { Freshness } from "../hooks/useCaseData";
import type { SyncActivity } from "../hooks/useSyncStatus";
import type { CardState, SyncStatus, UpdateSnapshot } from "../lib/api";

const caseData = vi.hoisted(() => ({
  current: {
    freshness: { kind: "none" } as Freshness,
    caseKey: null as string | null,
    refresh: vi.fn(),
    cancel: vi.fn(),
    snapshot: null,
    open: vi.fn(),
    clear: vi.fn(),
  },
}));

const sync = vi.hoisted(() => ({ current: { status: null, finished: 0 } as SyncActivity }));
const updates = vi.hoisted(() => ({ current: null as UpdateSnapshot | null }));
const card = vi.hoisted(() => ({ current: null as CardState | null }));

vi.mock("../hooks/useCaseData", () => ({ useCaseData: () => caseData.current }));
vi.mock("../hooks/useSyncStatus", () => ({ useSyncStatus: () => sync.current }));
vi.mock("../lib/api", () => ({
  api: {
    updates: { get: () => Promise.resolve(updates.current), cancel: vi.fn(), restart: vi.fn() },
    card: { status: () => Promise.resolve(card.current), unlock: vi.fn(), dismiss: vi.fn() },
    jobs: { cancel: vi.fn() },
    cases: { syncAll: vi.fn() },
  },
  CardError: class extends Error {},
  LockedError: class extends Error {},
}));

function status(over: Partial<SyncStatus> = {}): SyncStatus {
  return {
    running: null,
    pass: null,
    runningCases: [],
    cases: { total: 3, synced: 3, neverSynced: 0, failed: 0, off: 0 },
    lastFinishedAt: "2026-09-09T08:14:00+03:00",
    lastOutcome: "done",
    lastProblem: null,
    ...over,
  };
}

function renderStrip(pathname: string) {
  return render(
    <MemoryRouter initialEntries={[pathname]}>
      <AppBanners />
    </MemoryRouter>,
  );
}

function draw(pathname: string) {
  return renderStrip(pathname).container.querySelectorAll(".freshness");
}

const local: Freshness = {
  kind: "local",
  syncedAt: "2026-09-02T21:05:00+03:00",
  caseDisplay: "12345-05-26",
};

beforeEach(() => {
  caseData.current = { ...caseData.current, caseKey: null, freshness: { kind: "none" } };
  sync.current = { status: null, finished: 0 };
  updates.current = null;
  card.current = null;
});

/**
 * The strip is one row. Never two, never three, and never none when there is something to
 * say.
 *
 * Three bands grew here one at a time and nothing decided between them, so they stacked in
 * the order they happened to be written — and two of them could name *different cases at the
 * same time* while the reader looked at a list containing neither. Fixing the order helped
 * and was not enough: three rows are still three things to read before the screen begins,
 * and the one that matters is whichever the reader does not scan to.
 */
describe("one row, chosen by scope", () => {
  it("draws nothing when no band has anything to say", () => {
    expect(draw("/")).toHaveLength(0);
  });

  it("draws exactly one row when every band has something to say", async () => {
    updates.current = {
      contacting: "https://github.com/zomer-g/ahabal-releases",
      phase: "downloading",
      bytesReceived: 12 * 1024 * 1024,
      bytesTotal: 75 * 1024 * 1024,
    } as UpdateSnapshot;
    caseData.current = { ...caseData.current, caseKey: "12345-05-2026", freshness: local };
    sync.current = {
      status: status({
        running: {
          jobId: "j1",
          kind: "case",
          caseStorageKey: "12345-05-2026",
          caseDisplay: "12345-05-26",
          stage: "רשימות",
          portalStage: null,
          currentItem: null,
          completed: 3,
          total: 10,
        },
      }),
      finished: 0,
    };

    const { container } = renderStrip("/cases/12345-05-2026");

    // Awaited rather than asserted immediately: the update band answers from a promise, and
    // a synchronous assertion here would pass against the state *before* it resolved — which
    // is the one case this test exists to check.
    await screen.findByText(/מוריד גרסה חדשה/);
    expect(container.querySelectorAll(".freshness")).toHaveLength(1);
  });

  it("gives the row to the update, and keeps the sync visible at the end of it", async () => {
    // The one row goes to the widest scope — but a lawyer watching a sync must not have it
    // vanish behind an unrelated download, so it appends itself rather than being dropped.
    updates.current = {
      contacting: "https://github.com/zomer-g/ahabal-releases",
      phase: "checking",
      bytesReceived: 0,
      bytesTotal: 0,
    } as UpdateSnapshot;
    sync.current = {
      status: status({
        running: {
          jobId: "j1",
          kind: "case",
          caseStorageKey: "12345-05-2026",
          caseDisplay: "12345-05-26",
          stage: "רשימות",
          portalStage: null,
          currentItem: null,
          completed: 3,
          total: 10,
        },
      }),
      finished: 0,
    };

    draw("/");

    expect(await screen.findByText(/בודק אם קיימת גרסה חדשה/)).toBeTruthy();
    expect(screen.getByText(/מסנכרן/)).toBeTruthy();
    expect(screen.getByText("3/10")).toBeTruthy();
  });
});

/**
 * The band that describes a case may only appear on that case's own screen.
 *
 * The provider keeps whichever case was opened last and nothing ever cleared it, so the
 * band followed the reader around: leave a case for the list and it went on announcing that
 * case's sync over a list of ten others — at one point naming one case while the background
 * band underneath named a different one, on a screen showing neither.
 *
 * A sentence about something that is not on screen is worse than no sentence, because it is
 * read as being about what is.
 */
describe("the case band", () => {
  function showing(pathname: string, caseKey: string | null, freshness: Freshness) {
    caseData.current = { ...caseData.current, caseKey, freshness };
    return draw(pathname).length > 0;
  }

  it("shows on the screen of the case it describes", () => {
    expect(showing("/cases/12345-05-2026", "12345-05-2026", local)).toBe(true);
    expect(screen.getByText(/12345-05-26/)).toBeTruthy();
  });

  it("does not follow the reader out to the case list", () => {
    expect(showing("/", "12345-05-2026", local)).toBe(false);
  });

  it("does not appear over a different case", () => {
    // The worst of the three: the band names a case, the screen shows another, and the
    // freshness is read as belonging to what is in front of the reader.
    expect(showing("/cases/67890-03-2026", "12345-05-2026", local)).toBe(false);
  });

  it("stays away from the calendar and the settings screen", () => {
    expect(showing("/calendar", "12345-05-2026", local)).toBe(false);
    expect(showing("/settings", "12345-05-2026", local)).toBe(false);
  });

  it("shows on the case's document viewer, which is still that case", () => {
    // /cases/:key/doc/:id is the same case seen through one of its documents, so the
    // freshness of that case is still the freshness of what is on screen.
    expect(showing("/cases/12345-05-2026/doc/515532504", "12345-05-2026", local)).toBe(true);
  });

  it("shows nothing when no case has been opened", () => {
    expect(showing("/cases/12345-05-2026", null, { kind: "none" })).toBe(false);
  });

  it("survives a key that needed escaping in the path", () => {
    // Storage keys are plain today, but the route encodes them and a band that silently
    // stopped matching would be invisible rather than wrong — the harder failure to notice.
    expect(showing("/cases/12345%2F05", "12345/05", local)).toBe(true);
  });

  it("gives way to the list band once the reader leaves the case", () => {
    // The other half of the rule. Losing the case band on the list must not leave the strip
    // silent about work that is still running — it means the list's own line takes the row.
    sync.current = { status: status({ cases: { total: 3, synced: 1, neverSynced: 2, failed: 0, off: 0 } }), finished: 0 };
    caseData.current = { ...caseData.current, caseKey: "12345-05-2026", freshness: local };

    expect(draw("/")).toHaveLength(1);
    expect(screen.getByText(/טרם סונכרנו/)).toBeTruthy();
  });
});

/**
 * What the tracked list says about itself, and the one thing it must never say.
 *
 * "עודכן" is a promise. A list holding a case נט המשפט refused has not been brought up to
 * date, and summarising it as current is the failure the whole layer exists to prevent,
 * wearing a success badge.
 */
describe("the list band", () => {
  it("says how many have never been fetched, and when the last sync ended", () => {
    sync.current = {
      status: status({ cases: { total: 5, synced: 2, neverSynced: 3, failed: 0, off: 0 } }),
      finished: 0,
    };

    draw("/");
    expect(screen.getByText(/3/)).toBeTruthy();
    expect(screen.getByText(/טרם סונכרנו/)).toBeTruthy();
  });

  it("does not count cases switched off as waiting, nor offer to sync them", () => {
    // The screenshot this came from: a scan added 188 cases, left 180 of them off, and the
    // strip read "188 תיקים טרם סונכרנו · סנכרנו הכול" — a promise no button here keeps.
    sync.current = {
      status: status({ cases: { total: 197, synced: 9, neverSynced: 8, failed: 0, off: 180 } }),
      finished: 0,
    };

    draw("/");
    expect(screen.getByText(/תיקים שמתעדכנים אוטומטית טרם סונכרנו/)).toBeTruthy();
    expect(screen.getByText(/עם עדכון אוטומטי כבוי/)).toBeTruthy();
    expect(screen.queryByText(/188/)).toBeNull();
    expect(screen.queryByRole("button", { name: "סנכרנו הכול" })).toBeNull();
    expect(screen.getByRole("button", { name: "סנכרנו את התיקים המתעדכנים" })).toBeTruthy();
  });

  it("does not call a list of switched-off cases up to date", () => {
    sync.current = {
      status: status({ cases: { total: 4, synced: 0, neverSynced: 0, failed: 0, off: 4 } }),
      finished: 0,
    };

    draw("/");
    expect(screen.getByText(/עדכון אוטומטי כבוי בכל התיקים/)).toBeTruthy();
    expect(screen.queryByText(/מעודכנים/)).toBeNull();
  });

  it("never reports a list containing a refused case as up to date", () => {
    sync.current = {
      status: status({ cases: { total: 5, synced: 4, neverSynced: 0, failed: 1, off: 0 } }),
      finished: 0,
    };

    const rows = draw("/");
    expect(rows).toHaveLength(1);
    expect(rows[0].className).toContain("is-failed");
    expect(screen.getByText(/לא ניתן/)).toBeTruthy();
    expect(screen.queryByText(/כל התיקים שלי מעודכנים/)).toBeNull();
  });

  it("does not call a pass that failed 'up to date' either", () => {
    // The same rule one level up: "אין מה לדווח" and "לא הצלחנו לשאול" are both *nothing to
    // install*, and only one of them says this list is current.
    sync.current = {
      status: status({ lastOutcome: "failed", lastProblem: "הדפדפן הפנימי לא היה מוכן." }),
      finished: 0,
    };

    draw("/");
    expect(screen.getByText(/לא הושלם/)).toBeTruthy();
    expect(screen.queryByText(/כל התיקים שלי מעודכנים/)).toBeNull();
  });

  it("says everything is current only when there is a finish to point at", () => {
    sync.current = { status: status(), finished: 0 };
    draw("/");
    expect(screen.getByText(/כל התיקים שלי מעודכנים/)).toBeTruthy();
  });

  it("stays silent about a list that is current but never synced here", () => {
    // "up to date" with no timestamp behind it is a claim rather than a report.
    sync.current = { status: status({ lastFinishedAt: null, lastOutcome: null }), finished: 0 };
    expect(draw("/")).toHaveLength(0);
  });

  it("does not announce background work to a screen reader", () => {
    // The sweep ticks through every document of every case. A live region would interrupt
    // continuously about work nobody asked for and nobody can act on.
    sync.current = {
      status: status({
        running: {
          jobId: "s1",
          kind: "sweep",
          caseStorageKey: null,
          caseDisplay: "12345-05-26",
          stage: "משלים מסמכים ברקע",
          portalStage: null,
          currentItem: "כתב הגנה",
          completed: 19,
          total: 30,
        },
      }),
      finished: 0,
    };

    const rows = draw("/");
    expect(rows).toHaveLength(1);
    expect(rows[0].getAttribute("aria-live")).toBe("off");
    expect(rows[0].getAttribute("role")).toBeNull();
  });
});

/**
 * "Updated" is a claim about the files, not only the lists.
 *
 * Reported live: a case read "עודכן" a moment after it was added, and opening it showed no
 * documents — they were still coming down behind the lists. Neither the list's row nor the
 * case's own row may make that claim while files are missing, and a case the card could not
 * reach is not drawn as a failure.
 */
describe("the lists landing is not the case being here", () => {
  it("does not call the list up to date while documents are still missing", () => {
    sync.current = {
      status: status({ cases: { total: 3, synced: 3, neverSynced: 0, failed: 0, off: 0, incomplete: 2 } }),
      finished: 0,
    };

    draw("/");
    expect(screen.queryByText(/כל התיקים שלי מעודכנים/)).toBeNull();
    expect(screen.getByText(/עדיין חסרים מסמכים במחשב/)).toBeTruthy();
  });

  it("says, on the case, how many of its documents are on this machine", () => {
    caseData.current = {
      ...caseData.current,
      caseKey: "12345-05-2026",
      freshness: {
        kind: "synced",
        syncedAt: "2026-09-02T21:05:00+03:00",
        caseDisplay: "12345-05-26",
        at: "2026-09-02T21:06:00+03:00",
        documents: { known: 12, local: 3, failed: 0, portalCollected: true, missing: 9, complete: false },
      },
    };

    const [row] = draw("/cases/12345-05-2026");
    expect(row.textContent).toContain("רשימות התיק עודכנו");
    expect(row.textContent).not.toContain("מעודכן מהשרת");
    expect(row.textContent).toContain("3 מתוך 12 מסמכים במחשב");
  });

  it("says a case is up to date once every document is here", () => {
    caseData.current = {
      ...caseData.current,
      caseKey: "12345-05-2026",
      freshness: {
        kind: "synced",
        syncedAt: "2026-09-02T21:05:00+03:00",
        caseDisplay: "12345-05-26",
        at: "2026-09-02T21:06:00+03:00",
        documents: { known: 4, local: 4, failed: 0, portalCollected: true, missing: 0, complete: true },
      },
    };

    const [row] = draw("/cases/12345-05-2026");
    expect(row.textContent).toContain("מעודכן מהשרת");
    expect(row.textContent).toContain("כל 4 המסמכים במחשב");
  });

  it("says a case is not syncing because the card is out, without drawing a failure", () => {
    caseData.current = {
      ...caseData.current,
      caseKey: "12345-05-2026",
      freshness: {
        kind: "paused",
        syncedAt: null,
        caseDisplay: "12345-05-26",
        message: "הכרטיס החכם אינו מחובר — התיקים אינם מסתנכרנים כרגע.",
      },
    };

    const rows = draw("/cases/12345-05-2026");
    expect(rows).toHaveLength(1);
    expect(rows[0].textContent).toContain("אינם מסתנכרנים כרגע");
    expect(rows[0].className).not.toContain("failed");
  });
});

/**
 * A failed update check may not take the row from the card's code.
 *
 * Reported live on 0.7.0: the check failed, its row is not dismissible by design, and it
 * outranked everything — so the one row that holds "הזינו קוד וסנכרנו" never appeared, and
 * with no other way to enter the code, nothing could sync. A check fails whenever the feed is
 * unreachable or its manifest has expired, so this would have reached every installation at
 * once. The failure keeps being said, as a token at the end of the row the card won.
 */
describe("a failed update check and the card's code", () => {
  function failedCheck(): UpdateSnapshot {
    return {
      contacting: null,
      phase: "failed",
      lastOutcome: "Failed",
      lastProblem: "קובץ פרטי הגרסה אינו מיועד לתוכנה הזו או לערוץ העדכונים שלה.",
    } as UpdateSnapshot;
  }

  function codeWanted(): CardState {
    return {
      monitoring: true,
      certificateConfigured: true,
      cardInReader: true,
      certificateOnCard: true,
      unlocked: false,
      needsUnlock: true,
      dismissed: false,
      unlocking: false,
      checkedAt: "2026-11-07T17:53:28+02:00",
      readerProblem: null,
      unlockProblem: null,
    };
  }

  it("still offers the button that asks for the code", async () => {
    updates.current = failedCheck();
    card.current = codeWanted();

    const { container } = renderStrip("/");

    expect(await screen.findByRole("button", { name: "הזינו קוד וסנכרנו" })).toBeTruthy();
    expect(container.querySelectorAll(".freshness")).toHaveLength(1);
  });

  it("and does not go silent about the check that failed", async () => {
    updates.current = failedCheck();
    card.current = codeWanted();

    renderStrip("/");

    await screen.findByRole("button", { name: "הזינו קוד וסנכרנו" });
    expect(screen.getByText(/בדיקת העדכון נכשלה/)).toBeTruthy();
  });

  it("keeps the whole row once the code is not wanted", async () => {
    updates.current = failedCheck();

    renderStrip("/");

    expect(await screen.findByText(/לא ניתן היה לבדוק אם קיימת גרסה חדשה/)).toBeTruthy();
  });

  it("still gives the row to an update in flight", async () => {
    // Only the failure steps down. A request that is open now is the indication this
    // program owes for reaching a server nobody asked it to reach.
    updates.current = {
      contacting: "https://github.com/zomer-g/ahabal-releases",
      phase: "checking",
      bytesReceived: 0,
      bytesTotal: 0,
    } as UpdateSnapshot;
    card.current = codeWanted();

    renderStrip("/");

    expect(await screen.findByText(/בודק אם קיימת גרסה חדשה/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "הזינו קוד וסנכרנו" })).toBeNull();
  });
});
