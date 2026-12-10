import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { AppBanners } from "./AppBanners";
import type { SyncActivity } from "../hooks/useSyncStatus";
import type { CardState, RunningSync, SyncStatus } from "../lib/api";

const card = vi.hoisted(() => ({
  current: null as CardState | null,
  unlock: vi.fn(),
  dismiss: vi.fn(),
}));

const sync = vi.hoisted(() => ({ current: { status: null, finished: 0 } as SyncActivity }));

vi.mock("../hooks/useCaseData", () => ({
  useCaseData: () => ({
    freshness: { kind: "none" },
    caseKey: null,
    refresh: vi.fn(),
    cancel: vi.fn(),
    snapshot: null,
    open: vi.fn(),
    clear: vi.fn(),
  }),
}));
vi.mock("../hooks/useSyncStatus", () => ({ useSyncStatus: () => sync.current }));
vi.mock("../lib/api", () => ({
  api: {
    updates: { get: () => Promise.resolve(null), cancel: vi.fn(), restart: vi.fn() },
    jobs: { cancel: vi.fn() },
    cases: { syncAll: vi.fn() },
    card: {
      status: () => Promise.resolve(card.current),
      unlock: card.unlock,
      dismiss: card.dismiss,
    },
  },
  CardError: class extends Error {},
  LockedError: class extends Error {},
}));

function cardState(over: Partial<CardState> = {}): CardState {
  return {
    monitoring: true,
    certificateConfigured: true,
    cardInReader: true,
    certificateOnCard: true,
    unlocked: false,
    needsUnlock: true,
    dismissed: false,
    unlocking: false,
    checkedAt: "2026-09-12T13:00:00+03:00",
    readerProblem: null,
    unlockProblem: null,
    ...over,
  };
}

function status(over: Partial<SyncStatus> = {}): SyncStatus {
  return {
    running: null,
    pass: null,
    runningCases: [],
    cases: { total: 3, synced: 3, neverSynced: 0, failed: 0, off: 0 },
    lastFinishedAt: "2026-09-12T08:14:00+03:00",
    lastOutcome: "done",
    lastProblem: null,
    ...over,
  };
}

function running(over: Partial<RunningSync>): RunningSync {
  return {
    jobId: "j1",
    kind: "case",
    caseStorageKey: null,
    caseDisplay: null,
    stage: "ממתין",
    portalStage: null,
    currentItem: null,
    completed: 0,
    total: 0,
    ...over,
  };
}

function renderStrip() {
  return render(
    <MemoryRouter initialEntries={["/"]}>
      <AppBanners />
    </MemoryRouter>,
  );
}

beforeEach(() => {
  card.current = null;
  card.unlock.mockReset();
  card.dismiss.mockReset();
  sync.current = { status: null, finished: 0 };
});

describe("the card band", () => {
  it("says the code is wanted when the chosen card is in the reader", async () => {
    card.current = cardState();
    renderStrip();

    expect(await screen.findByText("הכרטיס החכם מחובר")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "הזינו קוד וסנכרנו" })).toBeInTheDocument();
  });

  it("asks the card for its code only when the button is pressed", async () => {
    // docs/STATUS.md §7: a PIN is never automatic. Drawing the row must not be what opens
    // the dialogs — only the press may.
    card.current = cardState();
    card.unlock.mockResolvedValue(cardState({ unlocked: true, needsUnlock: false }));
    renderStrip();

    const button = await screen.findByRole("button", { name: "הזינו קוד וסנכרנו" });
    expect(card.unlock).not.toHaveBeenCalled();

    await userEvent.click(button);
    expect(card.unlock).toHaveBeenCalledTimes(1);
  });

  it("outranks the list, because nothing on the list moves until the code is entered", async () => {
    card.current = cardState();
    sync.current = {
      status: status({ cases: { total: 3, synced: 0, neverSynced: 3, failed: 0, off: 0 }, lastFinishedAt: null }),
      finished: 0,
    };
    renderStrip();

    await screen.findByText("הכרטיס החכם מחובר");
    expect(screen.queryByText(/טרם סונכרנו/)).not.toBeInTheDocument();
  });

  it("keeps a running check on the row and says the card is out at the end of it", async () => {
    card.current = cardState({ cardInReader: false, certificateOnCard: false, needsUnlock: false });
    sync.current = {
      status: status({ running: running({ kind: "watchAll", caseDisplay: "21001-08-21", total: 2 }) }),
      finished: 0,
    };
    renderStrip();

    expect(await screen.findByText(/נבדקים רק תיקים ציבוריים במעקב/)).toBeInTheDocument();
    expect(screen.getByText("ברקע: בודק תיקים במעקב")).toBeInTheDocument();
  });

  it("says the card is out as a row of its own when nothing else has anything to say", async () => {
    card.current = cardState({ cardInReader: false, certificateOnCard: false, needsUnlock: false });
    renderStrip();

    expect(await screen.findByText("הכרטיס החכם אינו מחובר")).toBeInTheDocument();
  });

  it("does not offer the code for a card whose certificate was not the one chosen", async () => {
    card.current = cardState({ certificateOnCard: false, needsUnlock: false });
    renderStrip();

    expect(await screen.findByText("בקורא יש כרטיס, אך לא זה שהתעודה שלו נבחרה")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "הזינו קוד וסנכרנו" })).not.toBeInTheDocument();
  });

  it("says the cases are syncing when only the court's half opened, and asks only for the site", async () => {
    // 4.11: one dialog, the code typed, and the same "the card did not open" strip again —
    // while ממשק בתי תוכנה was open and nothing was synced from it.
    card.current = cardState({
      courtUnlocked: true,
      unlockProblem: "הקוד הראשון התקבל, והתיקים מסתנכרנים מממשק בתי תוכנה. אתר נט המשפט לא נפתח.",
    });
    renderStrip();

    expect(await screen.findByText("התיקים מסתנכרנים מממשק בתי תוכנה")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "נסו שוב את אתר נט המשפט" })).toBeInTheDocument();
    expect(screen.queryByText("הכרטיס החכם מחובר")).not.toBeInTheDocument();
  });

  it("sends the lawyer to settings when that is where the fix is", async () => {
    card.current = cardState({
      unlockFixInSettings: true,
      unlockProblem: "ממשק בתי תוכנה לא נפתח: מספר הזהות לא נקרא מהתעודה.",
    });
    renderStrip();

    expect(await screen.findByRole("link", { name: "להגדרות" })).toBeInTheDocument();
  });

  it("says nothing once the card is open", async () => {
    card.current = cardState({ unlocked: true, needsUnlock: false });
    const { container } = renderStrip();

    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(container.querySelectorAll(".freshness")).toHaveLength(0);
  });
});

describe("what the strip calls a public decision being fetched", () => {
  it("names it, instead of a bare 'מסנכרן' over a stop-the-sync button", async () => {
    sync.current = {
      status: status({
        running: running({ kind: "watchDocument", caseStorageKey: "21001-08-2021", caseDisplay: "21001-08-21" }),
      }),
      finished: 0,
    };
    renderStrip();

    expect(await screen.findByText("מוריד החלטה מהאתר הציבורי")).toBeInTheDocument();
    expect(screen.queryByText("מסנכרן")).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "עצור" })).toBeInTheDocument();
  });
});
