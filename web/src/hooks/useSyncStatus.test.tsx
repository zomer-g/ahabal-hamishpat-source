import { act, renderHook, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { useApi } from "./useApi";
import { useSyncStatus } from "./useSyncStatus";
import { api, type SyncStatus } from "../lib/api";

vi.mock("../lib/api", () => ({
  api: { jobs: { status: vi.fn() } },
  CardError: class extends Error {},
  LockedError: class extends Error {},
}));

const ask = vi.mocked(api.jobs.status);

function status(runningCases: string[], over: Partial<SyncStatus> = {}): SyncStatus {
  return {
    running:
      runningCases.length > 0
        ? {
            jobId: `job-${runningCases[0]}`,
            kind: "case",
            caseStorageKey: runningCases[0],
            caseDisplay: "12345-05-26",
            stage: "רשימות",
            portalStage: null,
            currentItem: null,
            completed: 1,
            total: 3,
          }
        : null,
    pass: null,
    runningCases,
    cases: { total: 2, synced: 1, neverSynced: 1, failed: 0, off: 0 },
    lastFinishedAt: null,
    lastOutcome: null,
    lastProblem: null,
    ...over,
  };
}

beforeEach(() => {
  vi.useFakeTimers();
  ask.mockReset();
});

afterEach(() => {
  vi.useRealTimers();
});

async function settle(ms = 0) {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(ms);
  });
}

/**
 * The mismatch a live run produced: a strip reading "מעודכן מהשרת · הסנכרון הסתיים בשעה
 * 17:26" over a list of cards every one of which still read "טרם עודכן" — including the very
 * case the strip had just named.
 *
 * Nothing was wrong on disk. The strip polled the job it was watching; the case list read
 * `/api/cases` once when it mounted and never went back. Open a case, return to the list
 * while the sync is still running, and everything the list says is from before it finished —
 * indefinitely. Two things on one screen disagreeing, and the wrong one is the one a lawyer
 * acts on: "טרם עודכן" is what tells them not to bother opening the case.
 *
 * This hook is the answer to it: one poll that the strip and every card read from, so they
 * cannot be a tick apart.
 */
describe("noticing a sync finish", () => {
  it("reports which cases are being fetched", async () => {
    ask.mockResolvedValue(status(["12345-05-2026"]));

    const { result } = renderHook(() => useSyncStatus());
    await settle();

    expect(result.current.status?.runningCases).toContain("12345-05-2026");
    expect(result.current.finished).toBe(0);
  });

  it("counts a case that stops, whatever it stopped as", async () => {
    ask.mockResolvedValue(status(["12345-05-2026"]));
    const { result } = renderHook(() => useSyncStatus());
    await settle();

    ask.mockResolvedValue(status([]));
    await settle(2600);

    expect(result.current.status?.runningCases).toHaveLength(0);
    expect(result.current.finished).toBe(1);
  });

  it("counts a failed sync too, because the card has to stop saying it is fetching", async () => {
    // A refused case does not become fresh — it becomes "לא ניתן לעדכן", with the reason.
    // Either way the list has to re-read; leaving it mid-fetch for ever is the same stale
    // screen by another route.
    ask.mockResolvedValue(status(["67890-03-2026"]));
    const { result } = renderHook(() => useSyncStatus());
    await settle();

    ask.mockResolvedValue(
      status([], { cases: { total: 2, synced: 1, neverSynced: 0, failed: 1, off: 0 } }),
    );
    await settle(2600);

    expect(result.current.finished).toBe(1);
  });

  it("counts every case in a fetch-everything pass, not just the last", async () => {
    // Why this is a counter and not a flag: a "משכו הכול" run finishes each case in turn,
    // and the list has to re-read after each — otherwise the cards catch up one release
    // behind, or only when the whole pass ends.
    ask.mockResolvedValue(status(["a", "b"]));
    const { result } = renderHook(() => useSyncStatus());
    await settle();

    ask.mockResolvedValue(status(["b"]));
    await settle(2600);
    expect(result.current.finished).toBe(1);

    ask.mockResolvedValue(status([]));
    await settle(2600);
    expect(result.current.finished).toBe(2);
  });

  it("does not churn while nothing changes", async () => {
    // The poll runs every couple of seconds for as long as the list is open. Returning a
    // fresh object each time would re-render every card on every tick.
    ask.mockResolvedValue(status(["12345-05-2026"]));
    const { result } = renderHook(() => useSyncStatus());
    await settle();

    const first = result.current;
    await settle(7800);

    expect(result.current).toBe(first);
  });

  it("re-renders when the counters move but the same case is still running", async () => {
    // The counterpart to the check above: a progress line that froze at "1/3" for twenty
    // minutes would be the same failure as a stale card, wearing a spinner.
    ask.mockResolvedValue(status(["12345-05-2026"]));
    const { result } = renderHook(() => useSyncStatus());
    await settle();

    const first = result.current;
    const moved = status(["12345-05-2026"]);
    moved.running!.completed = 2;
    ask.mockResolvedValue(moved);
    await settle(2600);

    expect(result.current).not.toBe(first);
    expect(result.current.status?.running?.completed).toBe(2);
  });

  it("keeps the last known answer when a poll fails", async () => {
    // A poll nobody is waiting on must not empty the strip. A failed read is not the answer
    // "nothing is happening" — it is no answer at all. The next tick retries.
    ask.mockResolvedValue(status(["12345-05-2026"]));
    const { result } = renderHook(() => useSyncStatus());
    await settle();

    ask.mockRejectedValue(new Error("host went away"));
    await settle(2600);

    expect(result.current.status?.runningCases).toContain("12345-05-2026");
  });
});

describe("a refresh nobody asked for", () => {
  it("keeps what is on screen instead of blanking it", async () => {
    // The counterpart to the fix above. `reload()` blanks to "loading" — right for a
    // navigation, wrong for a background refresh: a fetch-everything pass would flicker the
    // whole case list through "טוען את רשימת התיקים…" once per case.
    vi.useRealTimers();
    let answer = "first";
    const { result } = renderHook(() => useApi(() => Promise.resolve(answer), []));

    await waitFor(() => expect(result.current.state.status).toBe("ready"));

    answer = "second";
    act(() => result.current.reload({ quiet: true }));

    // Never passes through "loading" on the way.
    expect(result.current.state.status).toBe("ready");
    await waitFor(() =>
      expect(result.current.state).toEqual({ status: "ready", data: "second" }),
    );
  });

  it("still blanks for a reload someone pressed", async () => {
    vi.useRealTimers();
    const { result } = renderHook(() => useApi(() => Promise.resolve("x"), []));
    await waitFor(() => expect(result.current.state.status).toBe("ready"));

    act(() => result.current.reload());

    expect(result.current.state.status).toBe("loading");

    // Settled before the test ends. Left hanging, the refetch resolves after teardown and
    // React reports a state update outside act() — a warning that is noise here, and noise
    // in a suite is how a real warning gets scrolled past.
    await waitFor(() => expect(result.current.state.status).toBe("ready"));
  });
});
