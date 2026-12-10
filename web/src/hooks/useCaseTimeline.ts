import { useCallback, useEffect, useState } from "react";

import { api, type CaseTimeline } from "../lib/api";

export interface CaseTimelineState {
  timeline: CaseTimeline | null;
  loading: boolean;
  /** Set only when the local read itself failed — never when a source came back empty. */
  error: string | null;
  reload: () => void;
}

/**
 * The case's whole contents, merged, read from disk.
 *
 * Reads only what is already on this machine, like every other screen here: opening a case
 * must not reach נט המשפט, which rate-limits and whose route costs a PIN entry.
 *
 * @param refreshedAt
 * Changes whenever a sync finishes, however it finished. A failed API sync can still have
 * left fresh pleas and hearings on disk — the portal half writes its own results and never
 * fails the job — so the reload is keyed on the sync ending rather than on it succeeding.
 */
export function useCaseTimeline(
  caseKey: string,
  refreshedAt: string | null,
): CaseTimelineState {
  const [timeline, setTimeline] = useState<CaseTimeline | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [nonce, setNonce] = useState(0);

  const reload = useCallback(() => setNonce((n) => n + 1), []);

  useEffect(() => {
    if (!caseKey) return;

    let cancelled = false;
    setLoading(true);

    api.cases
      .timeline(caseKey)
      .then((result) => {
        if (cancelled) return;
        setTimeline(result);
        setError(null);
      })
      .catch((e: unknown) => {
        if (cancelled) return;
        // Whatever was already on screen stays there. A failed re-read is not a reason to
        // blank a case file that was rendering correctly a moment ago.
        setError(e instanceof Error ? e.message : "לא ניתן לקרוא את תוכן התיק מהמחשב.");
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [caseKey, refreshedAt, nonce]);

  return { timeline, loading, error, reload };
}
