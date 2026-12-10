import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useRef,
  useState,
  type ReactNode,
} from "react";

import { api, type CaseSnapshot, type DocumentCoverage, type SyncJob } from "../lib/api";

export type Freshness =
  | { kind: "none" }
  | { kind: "loading" }
  /** Showing what is on disk. syncedAt is null when the case has never been synced. */
  | {
      kind: "local";
      syncedAt: string | null;
      caseDisplay: string;
      documents?: DocumentCoverage | null;
    }
  | { kind: "syncing"; syncedAt: string | null; caseDisplay: string; job: SyncJob }
  /**
   * A sync finished in this session — the banner says so, with the time.
   *
   * `note` carries something worth knowing about a sync that nonetheless worked, such as a
   * case ממשק בתי תוכנה refuses while נט המשפט serves it. It is deliberately not the
   * failed state: painting a working case red is what sent a live user looking for a fault
   * that was not there.
   */
  | {
      kind: "synced";
      syncedAt: string;
      caseDisplay: string;
      at: string;
      note?: string | null;
      /**
       * How many of the documents the lists name are on this machine. The sync ending is the
       * lists landing; the files come down after it, and "מעודכן" said over a case none of
       * whose files had arrived is what sent a lawyer into an empty case.
       */
      documents?: DocumentCoverage | null;
    }
  | { kind: "failed"; syncedAt: string | null; caseDisplay: string; message: string }
  /**
   * Not started, because the card it needs is not in the reader. Not a failure: what is on
   * disk is shown as it is, and the card's return brings it up to date.
   */
  | { kind: "paused"; syncedAt: string | null; caseDisplay: string; message: string };

interface CaseDataValue {
  snapshot: CaseSnapshot | null;
  freshness: Freshness;
  /**
   * The case the freshness above is about, or null.
   *
   * Exposed so the banner can refuse to describe a case that is not on screen. Nothing ever
   * cleared this provider on navigation, so the strip used to follow the reader out of a
   * case and go on announcing it over a list of ten others.
   */
  caseKey: string | null;
  /**
   * Loads the local snapshot and starts a background refresh.
   *
   * `refresh: false` loads and shows without asking the server — for a case whose tab is
   * brought forward again, which is looking at it, not opening it. A sync already running for
   * it is joined either way, so its progress is still shown.
   */
  open: (caseKey: string, options?: { refresh?: boolean }) => void;
  /** Forces a refresh of the case currently open. */
  refresh: () => void;
  /**
   * Refreshes the open case ahead of every other, and has its documents and attachments
   * fetched before any other case's.
   */
  refreshFirst: () => void;
  /** Stops the running sync. Everything already fetched is kept. */
  cancel: () => Promise<void>;
  clear: () => void;
}

const CaseDataContext = createContext<CaseDataValue | null>(null);

/**
 * Local-first case data.
 *
 * Every case screen reads from disk and renders immediately, then a refresh runs behind
 * it. The alternative — waiting for נט המשפט on every visit — costs about 75 seconds per
 * case for the three lists, which makes a working application feel broken.
 *
 * The freshness state lives here rather than in the case screen because the banner that
 * reports it sits in the app chrome, above the router. Whatever the user is looking at,
 * the banner can say whether it came from disk or from the server, and when.
 */
export function CaseDataProvider({ children }: { children: ReactNode }) {
  const [snapshot, setSnapshot] = useState<CaseSnapshot | null>(null);
  const [freshness, setFreshness] = useState<Freshness>({ kind: "none" });

  // Mirrored into state as well as the ref: the ref is what the async callbacks compare
  // against, and a ref alone cannot re-render the banner that reads it.
  const [caseKey, setCaseKey] = useState<string | null>(null);
  const currentKey = useRef<string | null>(null);
  const pollTimer = useRef<number | null>(null);

  const stopPolling = useCallback(() => {
    if (pollTimer.current !== null) {
      clearInterval(pollTimer.current);
      pollTimer.current = null;
    }
  }, []);

  /** Re-reads the disk after a sync so the screen shows what was just fetched. */
  const reloadSnapshot = useCallback(async (caseKey: string) => {
    const fresh = await api.cases.snapshot(caseKey);
    setSnapshot(fresh);
    return fresh;
  }, []);

  const watchJob = useCallback(
    (caseKey: string, job: SyncJob) => {
      stopPolling();

      pollTimer.current = window.setInterval(async () => {
        try {
          const latest = await api.jobs.get(job.id);
          if (currentKey.current !== caseKey) return stopPolling();

          if (latest.status === "running") {
            setFreshness((f) =>
              f.kind === "syncing" ? { ...f, job: latest } : f,
            );
            return;
          }

          stopPolling();
          const fresh = await reloadSnapshot(caseKey);

          if (latest.status === "done") {
            setFreshness({
              kind: "synced",
              caseDisplay: fresh.caseDisplay,
              syncedAt: fresh.syncedAt ?? new Date().toISOString(),
              // The moment the sync finished, which is what the user is told.
              at: new Date().toISOString(),
              note: latest.note,
              documents: fresh.documents ?? null,
            });
            followDocuments(caseKey);
          } else if (latest.status === "paused") {
            setFreshness({
              kind: "paused",
              caseDisplay: fresh.caseDisplay,
              syncedAt: fresh.syncedAt,
              message: latest.error ?? "הסנכרון אינו פעיל כרגע.",
            });
          } else {
            setFreshness({
              kind: "failed",
              caseDisplay: fresh.caseDisplay,
              syncedAt: fresh.syncedAt,
              message:
                latest.status === "cancelled"
                  ? "הסנכרון בוטל. מוצג המידע השמור."
                  : (latest.error ?? "הסנכרון נכשל. מוצג המידע השמור."),
            });
          }
        } catch {
          /* transient; the next tick retries */
        }
      }, 2000);
    },
    // followDocuments is declared below and only reads refs and the stable setters.
    [reloadSnapshot, stopPolling],
  );

  /**
   * After a sync, goes on counting the case's documents until they are all here.
   *
   * The sync ends when the lists land; the files behind them come down afterwards, in the
   * background, about a minute each. A strip that froze on the count at that moment would go
   * on saying "3 מתוך 12" long after the twelfth arrived. Reads the disk only.
   */
  function followDocuments(caseKey: string) {
    stopPolling();

    pollTimer.current = window.setInterval(async () => {
      try {
        const fresh = await api.cases.snapshot(caseKey);
        if (currentKey.current !== caseKey) return stopPolling();

        setFreshness((f) =>
          f.kind === "synced" ? { ...f, documents: fresh.documents ?? null } : f,
        );

        if (!fresh.documents || fresh.documents.complete) {
          stopPolling();
          // The screen's own lists, now that every file behind them is here.
          setSnapshot(fresh);
        }
      } catch {
        /* transient; the next tick retries */
      }
    }, 10000);
  }

  const startSync = useCallback(
    async (caseKey: string, snap: CaseSnapshot, requested = false, priority = false) => {
      // Switched off for this case, and nobody pressed anything. Opening it shows what is
      // on disk and leaves it there — which is the whole meaning of the switch. An explicit
      // "update now" still goes through, because a setting that disabled the button in
      // front of you would be a trap rather than a preference.
      if (!snap.syncEnabled && !requested) return;

      try {
        // A sync may already be running from a previous visit; join it rather than
        // queueing a second one behind the same smart card.
        const job = snap.activeJobId
          ? await api.jobs.get(snap.activeJobId)
          : await api.cases.sync(caseKey, false, priority);

        if (currentKey.current !== caseKey) return;

        // Refused before it began: the card is not in the reader. Said as that, and not as a
        // sync that is about to run — nothing will, until the card is back.
        if (job.status === "paused") {
          setFreshness({
            kind: "paused",
            caseDisplay: snap.caseDisplay,
            syncedAt: snap.syncedAt,
            message: job.error ?? "הסנכרון אינו פעיל כרגע.",
          });
          return;
        }

        setFreshness({
          kind: "syncing",
          caseDisplay: snap.caseDisplay,
          syncedAt: snap.syncedAt,
          job,
        });
        watchJob(caseKey, job);
      } catch (e) {
        if (currentKey.current !== caseKey) return;
        setFreshness({
          kind: "failed",
          caseDisplay: snap.caseDisplay,
          syncedAt: snap.syncedAt,
          message: e instanceof Error ? e.message : "לא ניתן להתחיל סנכרון.",
        });
      }
    },
    [watchJob],
  );

  const open = useCallback(
    (caseKey: string, { refresh = true }: { refresh?: boolean } = {}) => {
      if (currentKey.current === caseKey) return;
      currentKey.current = caseKey;
      setCaseKey(caseKey);
      stopPolling();
      setFreshness({ kind: "loading" });

      api.cases
        .snapshot(caseKey)
        .then((snap) => {
          if (currentKey.current !== caseKey) return;
          setSnapshot(snap);
          // Render what is on disk before anything is asked of the server.
          setFreshness({
            kind: "local",
            caseDisplay: snap.caseDisplay,
            syncedAt: snap.syncedAt,
            documents: snap.documents ?? null,
          });
          if (refresh || snap.activeJobId) void startSync(caseKey, snap);
        })
        .catch((e: unknown) => {
          if (currentKey.current !== caseKey) return;
          setFreshness({
            kind: "failed",
            caseDisplay: caseKey,
            syncedAt: null,
            message: e instanceof Error ? e.message : "לא ניתן לקרוא את המידע המקומי.",
          });
        });
    },
    [startSync, stopPolling],
  );

  const refresh = useCallback(() => {
    const key = currentKey.current;
    // requested: someone pressed a button, so this runs even for a case whose automatic
    // updating is switched off.
    if (key && snapshot) void startSync(key, { ...snapshot, activeJobId: null }, true);
  }, [snapshot, startSync]);

  const refreshFirst = useCallback(() => {
    const key = currentKey.current;
    if (key && snapshot) void startSync(key, { ...snapshot, activeJobId: null }, true, true);
  }, [snapshot, startSync]);

  const cancel = useCallback(async () => {
    if (freshness.kind !== "syncing") return;
    try {
      await api.jobs.cancel(freshness.job.id);
    } catch {
      /* the poll below reports the real outcome either way */
    }
  }, [freshness]);

  const clear = useCallback(() => {
    currentKey.current = null;
    setCaseKey(null);
    stopPolling();
    setSnapshot(null);
    setFreshness({ kind: "none" });
  }, [stopPolling]);

  useEffect(() => stopPolling, [stopPolling]);

  return (
    <CaseDataContext.Provider value={{ snapshot, freshness, caseKey, open, refresh, refreshFirst, cancel, clear }}>
      {children}
    </CaseDataContext.Provider>
  );
}

export function useCaseData(): CaseDataValue {
  const value = useContext(CaseDataContext);
  if (!value) throw new Error("useCaseData must be used inside CaseDataProvider");
  return value;
}
