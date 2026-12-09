import { render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";

import WatchedPage from "./WatchedPage";
import type { SyncActivity } from "../hooks/useSyncStatus";
import { api, type WatchedCase } from "../lib/api";

const sync = vi.hoisted(() => ({ current: { status: null, finished: 0 } as SyncActivity }));

vi.mock("../hooks/useSyncStatus", () => ({ useSyncStatus: () => sync.current }));
vi.mock("../lib/api", () => ({
  api: { watched: { list: vi.fn(), add: vi.fn() } },
  CardError: class extends Error {},
  LockedError: class extends Error {},
}));

const list = vi.mocked(api.watched.list);

function watched(over: Partial<WatchedCase> = {}): WatchedCase {
  return {
    storageKey: "67001-11-2025",
    display: "67001-11-25",
    nickname: null,
    note: null,
    caseName: "זומר נ' פלוני",
    court: "המחוזי ירושלים",
    addedAt: "2026-09-01T09:00:00+03:00",
    lastCheckedAt: "2026-09-09T08:14:00+03:00",
    lastProblem: null,
    decisionCount: 5,
    enabled: true,
    ...over,
  };
}

function show() {
  return render(
    <MemoryRouter initialEntries={["/watched"]}>
      <WatchedPage />
    </MemoryRouter>,
  );
}

beforeEach(() => {
  sync.current = { status: null, finished: 0 };
  list.mockReset();
});

/**
 * The watch list — a list, and only a list.
 *
 * It used to be both the list and every case's contents, unfolding inline, which made scanning
 * ten cases impossible in order to read one badly. Reading a case is its own screen now; what
 * is pinned here is that this one answers a list's questions and no others.
 */
describe("תיקים במעקב", () => {
  it("says on every visit that the published record lags by 48 hours", async () => {
    // The sentence the whole feature rests on. Without it, "no new decisions" reads as "no
    // decision was given" — and a decision signed yesterday is simply not published yet.
    list.mockResolvedValue([watched()]);
    show();

    expect(await screen.findByText(/48 שעות/)).toBeInTheDocument();
    expect(screen.getByText(/אינו אומר שלא ניתנה/)).toBeInTheDocument();
  });

  it("links each case to its own screen, by a name that identifies it", async () => {
    // SC 2.4.9: the link text alone says which case it opens — never a bare "פתח".
    list.mockResolvedValue([watched()]);
    show();

    const link = await screen.findByRole("link", { name: /זומר נ' פלוני/ });
    expect(link).toHaveAttribute("href", "/watched/67001-11-2025");
    expect(link).toHaveTextContent("67001-11-25");
  });

  it("never dates a case whose check failed", async () => {
    // A stamp is a promise. "נבדק היום" over a case the site would not serve is a claim of
    // currency for work that did not happen.
    list.mockResolvedValue([
      watched({
        lastCheckedAt: null,
        lastProblem: "מסך התוצאות באתר הציבורי לא נטען.",
        caseName: null,
        decisionCount: 0,
      }),
    ]);

    show();

    expect(await screen.findByText("לא ניתן לעדכן")).toBeInTheDocument();

    // Twice on purpose: once on its own line so a list of ten can be scanned, and once inside
    // the mark as the screen-reader gloss on it.
    expect(screen.getAllByText(/מסך התוצאות באתר הציבורי לא נטען/)).toHaveLength(2);

    // And never a count beside it. "לא פורסמו החלטות" over a case the site would not serve is
    // the failure this layer exists to prevent, wearing a success badge.
    expect(screen.queryByText(/לא פורסמו החלטות/)).toBeNull();
  });

  it("tells a case with nothing published apart from one that was never read", async () => {
    list.mockResolvedValue([watched({ decisionCount: 0 })]);
    show();

    expect(await screen.findByText(/לא פורסמו החלטות בתיק זה/)).toBeInTheDocument();
  });

  it("says an empty list is empty rather than showing nothing", async () => {
    list.mockResolvedValue([]);
    show();

    expect(await screen.findByText(/הוסיפו מספר תיק למעלה/)).toBeInTheDocument();
  });

  it("offers to take a whole pasted line, not only a bare number", async () => {
    // The form used to refuse `ת"פ 21001-08-21 מדינת ישראל נ' פלוני` with a message about
    // characters that are not digits — technically true, and it asked the reader to do the
    // deleting themselves. The help text has to say that it no longer does.
    list.mockResolvedValue([]);
    show();

    expect(await screen.findByText(/אפשר גם להדביק שורה שלמה/)).toBeInTheDocument();
  });
});
