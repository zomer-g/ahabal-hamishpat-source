import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";

import WatchedDocumentPage from "./WatchedDocumentPage";
import {
  api,
  type SyncJob,
  type WatchedDecision,
  type WatchedDecisions,
} from "../lib/api";

vi.mock("../lib/api", () => ({
  api: {
    watched: {
      decisions: vi.fn(),
      fetchDocument: vi.fn(),
      documentUrl: (k: string, d: string) =>
        `/api/watched/${encodeURIComponent(k)}/decisions/${encodeURIComponent(d)}/content`,
    },
    jobs: { get: vi.fn() },
  },
  CardError: class extends Error {},
  LockedError: class extends Error {},
}));

const decisions = vi.mocked(api.watched.decisions);
const fetchDocument = vi.mocked(api.watched.fetchDocument);
const getJob = vi.mocked(api.jobs.get);

const file = {
  fileName: "14.04.2026 פסק דין [a_1].pdf",
  pages: 2,
  sizeBytes: 90_000,
  downloadedAt: "2026-09-12T20:37:16+03:00",
  sha256: "abc",
  hasTextLayer: false,
};

function decision(over: Partial<WatchedDecision> = {}): WatchedDecision {
  return {
    id: "a#1",
    fields: { DecisionSignatureDate: "14/04/2026", DecisionTypeName: "פסק דין" },
    labels: {},
    firstSeenAt: "2026-09-09T08:14:00+03:00",
    hasDocument: true,
    document: null,
    problem: null,
    ...over,
  };
}

function held(d: WatchedDecision): WatchedDecisions {
  return {
    storageKey: "67001-11-2025",
    display: "67001-11-25",
    caseName: "זומר נ' אלמוני",
    court: "המחוזי ירושלים",
    headers: [],
    collected: true,
    collectedAt: "2026-09-12T20:23:00+03:00",
    problem: null,
    decisions: [d],
  };
}

function job(over: Partial<SyncJob>): SyncJob {
  return { id: "j1", status: "running", stage: "מוריד עמודים", completed: 0, total: 0, ...over } as SyncJob;
}

function show(fromButton: boolean) {
  const pathname = "/watched/67001-11-2025/decisions/a%231";

  return render(
    <MemoryRouter initialEntries={[{ pathname, state: fromButton ? { start: true } : null }]}>
      <Routes>
        <Route path="/watched/:storageKey/decisions/:decisionId" element={<WatchedDocumentPage />} />
      </Routes>
    </MemoryRouter>,
  );
}

beforeEach(() => {
  decisions.mockReset();
  fetchDocument.mockReset();
  getJob.mockReset();
});

/**
 * A published decision, shown inside the application.
 *
 * What the screen replaces is a link that did nothing: it opened a new window, and the main
 * window refuses every new window. So what is pinned is that the decision is shown here, and
 * that a fetch in progress or refused says so rather than leaving an empty frame.
 */
describe("החלטה במעקב", () => {
  it("shows a decision already on this machine in a frame, with a copy to save", async () => {
    decisions.mockResolvedValue(held(decision({ document: file })));
    show(false);

    const frame = await screen.findByTitle("תצוגת פסק דין מיום 14/04/2026");
    expect(frame).toHaveAttribute("src", "/api/watched/67001-11-2025/decisions/a%231/content");

    expect(screen.getByRole("link", { name: /שמרו עותק/ })).toHaveAttribute("download", file.fileName);
    expect(screen.getByText(/אין בה שכבת טקסט/)).toBeInTheDocument();
    expect(fetchDocument).not.toHaveBeenCalled();
  });

  it("fetches when it is reached from the decision's button, and shows the decision when the job ends", async () => {
    decisions
      .mockResolvedValueOnce(held(decision()))
      .mockResolvedValue(held(decision({ document: file })));
    fetchDocument.mockResolvedValue(job({}));
    getJob.mockResolvedValue(job({ status: "done", completed: 2, total: 2 }));

    show(true);

    expect(await screen.findByTitle(/תצוגת/, {}, { timeout: 4000 })).toBeInTheDocument();
    expect(fetchDocument).toHaveBeenCalledTimes(1);
    expect(fetchDocument).toHaveBeenCalledWith("67001-11-2025", "a#1");
  });

  it("says what the site said when the fetch fails, and offers it again", async () => {
    // The job's own reason — not the stored one, which belongs to whatever attempt came before.
    decisions.mockResolvedValue(held(decision({ problem: "ניסיון קודם" })));
    fetchDocument.mockResolvedValue(job({}));
    getJob.mockResolvedValue(job({
      status: "failed",
      error: 'האתר הציבורי השיב "מסמך אינו זמין כעת." ולא פתח את המסמך.',
    }));

    show(true);

    const alert = await screen.findByRole("alert", {}, { timeout: 4000 });
    expect(alert).toHaveTextContent("מסמך אינו זמין כעת.");
    expect(screen.queryByTitle(/תצוגת/)).toBeNull();
    expect(screen.getByRole("button", { name: "נסו שוב" })).toBeInTheDocument();
  });

  it("asks first when it is reached any other way", async () => {
    // A reload or a notification is not a request to reach the site.
    decisions.mockResolvedValue(held(decision({ problem: "המציג לא החזיר אף עמוד." })));
    show(false);

    const button = await screen.findByRole("button", { name: "הורידו את ההחלטה מהאתר הציבורי" });
    expect(screen.getByText(/הניסיון הקודם נכשל/)).toBeInTheDocument();
    expect(fetchDocument).not.toHaveBeenCalled();

    fetchDocument.mockResolvedValue(job({}));
    getJob.mockResolvedValue(job({}));
    await userEvent.click(button);

    expect(fetchDocument).toHaveBeenCalledWith("67001-11-2025", "a#1");
  });
});
