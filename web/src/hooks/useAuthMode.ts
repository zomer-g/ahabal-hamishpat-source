import { useEffect, useState } from "react";

import { api, type AuthMode } from "../lib/api";

let cached: Promise<AuthMode | null> | null = null;

function load(): Promise<AuthMode | null> {
  try {
    return api.auth
      .get()
      .then((status) => status.runningMode ?? status.mode ?? null)
      .catch(() => {
        // Not remembered: a host that could not be reached this time may answer next time.
        cached = null;
        return null;
      });
  } catch {
    cached = null;
    return Promise.resolve(null);
  }
}

/**
 * The way into נט המשפט this run follows — for the sentences that differ between the two.
 *
 * A card installation is told that reaching נט המשפט costs a code on the card; an installation
 * that has no card must not be told that, because it is not true and it sends them looking for
 * a reader. Asked once per page load and shared, since it changes only through the wizard or the
 * settings screen, and both of those call `forgetAuthMode`.
 *
 * Null until known. A sentence that cannot tell yet keeps the card's wording, which is what
 * every installation was told before there was a choice.
 */
export function useAuthMode(): AuthMode | null {
  const [mode, setMode] = useState<AuthMode | null>(null);

  useEffect(() => {
    let cancelled = false;
    cached ??= load();
    void cached.then((found) => {
      if (!cancelled) setMode(found);
    });
    return () => {
      cancelled = true;
    };
  }, []);

  return mode;
}

/** Drops the remembered mode, after it has been changed. */
export function forgetAuthMode(): void {
  cached = null;
}
