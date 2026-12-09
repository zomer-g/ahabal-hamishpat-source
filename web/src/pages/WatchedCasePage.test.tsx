import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";

import WatchedCasePage from "./WatchedCasePage";
import type { SyncActivity } from "../hooks/useSyncStatus";
import {
  api,
  type WatchedCase,
  type WatchedDecision,
  type WatchedDecisions,
} from "../lib/api";

const sync = vi.hoisted(() => ({ current: { status: null, finished: 0 } as SyncActivity }));

vi.mock("../hooks/useSyncStatus", () => ({ useSyncStatus: () => sync.current }));
vi.mock("../lib/api", () => ({
  api: {
    watched: {
      list: vi.fn(),
      decisions: vi.fn(),
      check: vi.fn(),
      remove: vi.fn(),
      fetchDocument: vi.fn(),
      documentUrl: (k: string, d: string) =>
        `/api/watched/${encodeURIComponent(k)}/decisions/${encodeURIComponent(d)}/content`,
    },
  },
  CardError: class extends Error {},
  LockedError: class extends Error {},
}));

const list = vi.mocked(api.watched.list);
const decisions = vi.mocked(api.watched.decisions);
const fetchDocument = vi.mocked(api.watched.fetchDocument);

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
    decisionCount: 1,
    enabled: true,
    ...over,
  };
}

function decision(over: Partial<WatchedDecision> = {}): WatchedDecision {
  return {
    id: "a#1",
    fields: { DecisionSignatureDate: "14/04/2026", DecisionTypeName: "פסק דין" },
    labels: { DecisionSignatureDate: "תאריך מתן החלטה 1", DecisionTypeName: "סוג החלטה" },
    firstSeenAt: "2026-09-09T08:14:00+03:00",
    hasDocument: true,
    document: null,
    problem: null,
    ...over,
  };
}

function held(over: Partial<WatchedDecisions> = {}): WatchedDecisions {
  return {
    storageKey: "67001-11-2025",
    display: "67001-11-25",
    caseName: "זומר נ' פלוני",
    court: "המחוזי ירושלים",
    headers: [],
    collected: true,
    collectedAt: "2026-09-09T08:14:00+03:00",
    problem: null,
    decisions: [decision()],
    ...over,
  };
}

/** The screen a decision's link leads to, reduced to where it landed and what it was asked. */
function DecisionScreen() {
  return <p>מסך ההחלטה</p>;
}

function show() {
  return render(
    <MemoryRouter initialEntries={["/watched/67001-11-2025"]}>
      <Routes>
        <Route path="/watched/:storageKey" element={<WatchedCasePage />} />
        <Route path="/watched/:storageKey/decisions/:decisionId" element={<DecisionScreen />} />
      </Routes>
    </MemoryRouter>,
  );
}

beforeEach(() => {
  sync.current = { status: null, finished: 0 };
  list.mockReset();
  decisions.mockReset();
  fetchDocument.mockReset();
  list.mockResolvedValue([watched()]);
});

/**
 * One watched case, on its own screen — and what it must never let a reader conclude.
 *
 * Everything here comes from the published record, read with no certificate, which makes it
 * the source most likely to be trusted without question: nothing prompts, nothing fails
 * visibly, and it runs on a timer. So the tests are mostly about the distinctions it refuses
 * to collapse.
 */
describe("תיק במעקב", () => {
  it("shows the decisions under the site's own column names", async () => {
    // Never mapped onto names chosen here: a mapping written against columns nobody
    // catalogued is how a "תאריך הגשה" ends up displayed as a "תאריך החלטה".
    decisions.mockResolvedValue(held());
    show();

    expect(await screen.findByRole("columnheader", { name: "סוג החלטה" })).toBeInTheDocument();

    // The grid glues its sort marker into the header text ("תאריך מתן החלטה 1"). Trimmed of
    // the marker, and of nothing else.
    expect(screen.getByRole("columnheader", { name: "תאריך מתן החלטה" })).toBeInTheDocument();

    // When this machine first saw it, which is not when it was given.
    expect(screen.getByRole("columnheader", { name: "נראה כאן לראשונה" })).toBeInTheDocument();
  });

  it("tells a case that was never read apart from one with nothing published", async () => {
    // The same empty list, two completely different facts, and only one of them means nothing
    // has happened.
    decisions.mockResolvedValue(held({ collected: false, decisions: [], problem: "הדפדפן אינו זמין." }));
    const { unmount } = show();

    expect(await screen.findByText(/טרם נקרא מהאתר הציבורי/)).toBeInTheDocument();
    unmount();

    decisions.mockResolvedValue(held({ collected: true, decisions: [] }));
    show();

    expect(await screen.findByText(/לא נמצאו בו החלטות/)).toBeInTheDocument();
  });

  it("says the record lags, on this screen too", async () => {
    decisions.mockResolvedValue(held());
    show();

    expect(await screen.findByText(/48 שעות/)).toBeInTheDocument();
  });

  // ---- the document ------------------------------------------------------------------

  it("takes a decision that is not here yet to its own screen, which fetches it", async () => {
    // It used to be a button that started a background job and changed nothing on screen,
    // under the reason the previous attempt had failed. From the chair that is a button that
    // does nothing.
    decisions.mockResolvedValue(held());
    show();

    const link = await screen.findByRole("link", { name: "הורידו והציגו את המסמך" });

    // Encoded: a decision id carries a "#", and an unescaped one turns the rest of the address
    // into a fragment the router never sees.
    expect(link).toHaveAttribute("href", "/watched/67001-11-2025/decisions/a%231");

    await userEvent.click(link);

    expect(await screen.findByText("מסך ההחלטה")).toBeInTheDocument();
    // Asked of the next screen, not of this one.
    expect(fetchDocument).not.toHaveBeenCalled();
  });

  it("does not offer anything for a decision published without a document", async () => {
    // "Published with nothing attached" and "nobody has fetched it yet" are both no file
    // here, and only the second is worth a link. Offering one for the first produces a
    // download that can only ever fail.
    decisions.mockResolvedValue(held({ decisions: [decision({ hasDocument: false })] }));
    show();

    expect(await screen.findByText("לא צורף מסמך")).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "הורידו והציגו את המסמך" })).toBeNull();
  });

  it("opens a document already here inside the application, not in a window that never opens", async () => {
    // The old link carried target="_blank", and the main window refuses every new window —
    // pressing it did nothing at all.
    decisions.mockResolvedValue(held({
      decisions: [decision({
        document: {
          fileName: "14.04.2026 פסק דין [a_1].pdf",
          pages: 12,
          sizeBytes: 900_000,
          downloadedAt: "2026-09-10T01:00:00+03:00",
          sha256: "abc",
          hasTextLayer: false,
        },
      })],
    }));

    show();

    const link = await screen.findByRole("link", { name: "פתחו את המסמך" });
    expect(link).toHaveAttribute("href", "/watched/67001-11-2025/decisions/a%231");
    expect(link).not.toHaveAttribute("target");

    // Said rather than inferred from the source's name.
    expect(screen.getByText(/ללא שכבת טקסט/)).toBeInTheDocument();
    expect(screen.getByText(/12/)).toBeInTheDocument();
  });

  it("offers the document again with the reason the last attempt failed", async () => {
    // A link repeated in silence invites the same wait and the same result.
    decisions.mockResolvedValue(held({
      decisions: [decision({ problem: "המציג לא החזיר אף עמוד עבור המסמך הזה." })],
    }));

    show();

    expect(await screen.findByRole("link", { name: "הורידו והציגו את המסמך" })).toBeInTheDocument();
    expect(screen.getByText(/ההורדה הקודמת נכשלה/)).toBeInTheDocument();
    // Nothing promised when the server has not said a pass will try again.
    expect(screen.queryByText(/תנסה שוב בעצמה/)).not.toBeInTheDocument();
  });

  it("says a refused document will be tried again, when a pass will", async () => {
    decisions.mockResolvedValue(held({
      decisions: [decision({
        problem: 'האתר הציבורי לא מסר את המסמך כרגע ("מסמך אינו זמין כעת.").',
        retrying: true,
      })],
    }));

    show();

    expect(await screen.findByText(/תנסה שוב בעצמה בבדיקת המעקב הבאה/)).toBeInTheDocument();
  });
});
