import { useEffect, useRef, useState } from "react";

import { api, type SyncStatus } from "../lib/api";

export interface SyncActivity {
  /** The last answer the server gave, or null before the first one arrives. */
  status: SyncStatus | null;
  /**
   * Rises by one each time a case stops being fetched, whatever the outcome.
   *
   * A counter rather than a flag: during a pass over every case they finish one after
   * another, and a screen watching this has to re-read after each of them rather than once
   * at the end.
   */
  finished: number;
}

const IDLE: SyncActivity = { status: null, finished: 0 };

/**
 * The one poll every part of the application reads its sync state from.
 *
 * It replaces two hooks that asked two endpoints on two timers — `useCaseSyncs` at 2.5
 * seconds and `useSweep` at 5 — while the case strip polled a third. Three clocks over one
 * set of facts means two of them are always a tick behind, and the failure that produced is
 * recorded in `docs/STATUS.md` §6: the strip read "מעודכן מהשרת · הסנכרון הסתיים בשעה
 * 17:26" while every card beneath it, including the case the strip had just named, read
 * "טרם עודכן". Nothing was wrong on disk. Two halves of one screen simply disagreed, and
 * "טרם עודכן" is precisely the half that tells a lawyer not to bother opening the case.
 *
 * Polled rather than pushed, for the reasons the endpoints it replaces gave: it is a
 * loopback endpoint reading memory and the tracked list, so the cost is nil, and there is
 * no channel to push over.
 */
export function useSyncStatus(): SyncActivity {
  const [activity, setActivity] = useState<SyncActivity>(IDLE);

  // Compared against the next look to spot a case that has stopped. A ref rather than
  // state: it is bookkeeping between polls and nothing renders from it.
  const wasRunning = useRef<Set<string>>(new Set());

  useEffect(() => {
    let cancelled = false;

    async function look() {
      let status: SyncStatus;
      try {
        status = await api.jobs.status();
      } catch {
        // A poll nobody is waiting on cannot raise an error. The next tick retries, and
        // everything on screen goes on showing what it last knew rather than emptying —
        // a failed read is not the same answer as "nothing is happening".
        return;
      }

      if (cancelled) return;

      const running = new Set(status.runningCases);

      let stopped = 0;
      for (const key of wasRunning.current) {
        if (!running.has(key)) stopped++;
      }
      wasRunning.current = running;

      setActivity((previous) => {
        // Nothing finished and nothing visible changed: return the previous object so React
        // re-renders nothing. Without this the poll would re-render the whole case list for
        // ever, which on a long list is visible.
        if (stopped === 0 && same(previous.status, status)) return previous;
        return { status, finished: previous.finished + stopped };
      });
    }

    void look();
    const timer = window.setInterval(look, 2500);

    return () => {
      cancelled = true;
      clearInterval(timer);
    };
  }, []);

  return activity;
}

/**
 * Whether two answers would draw the same strip and the same cards.
 *
 * Compared field by field rather than by JSON, because the fields that move on every tick
 * are exactly the ones that matter — the stage, the counters, and which cases are running.
 */
function same(a: SyncStatus | null, b: SyncStatus): boolean {
  if (a === null) return false;

  if (a.lastFinishedAt !== b.lastFinishedAt || a.lastOutcome !== b.lastOutcome) return false;
  if (a.lastProblem !== b.lastProblem) return false;

  if (
    a.cases.total !== b.cases.total ||
    a.cases.synced !== b.cases.synced ||
    a.cases.neverSynced !== b.cases.neverSynced ||
    a.cases.failed !== b.cases.failed ||
    a.cases.off !== b.cases.off
  ) {
    return false;
  }

  if ((a.running === null) !== (b.running === null)) return false;
  if (
    a.running &&
    b.running &&
    (a.running.jobId !== b.running.jobId ||
      a.running.stage !== b.running.stage ||
      a.running.portalStage !== b.running.portalStage ||
      a.running.completed !== b.running.completed ||
      a.running.total !== b.running.total ||
      a.running.caseDisplay !== b.running.caseDisplay)
  ) {
    return false;
  }

  if ((a.pass === null) !== (b.pass === null)) return false;
  if (a.pass && b.pass && (a.pass.completed !== b.pass.completed || a.pass.total !== b.pass.total)) {
    return false;
  }

  if (a.runningCases.length !== b.runningCases.length) return false;
  const running = new Set(b.runningCases);
  return a.runningCases.every((key) => running.has(key));
}
