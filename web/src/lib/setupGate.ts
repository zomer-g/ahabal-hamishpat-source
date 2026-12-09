import { useSyncExternalStore } from "react";

/**
 * The signal that the first-run wizard is finished with.
 *
 * It exists because of a trap that made the application unusable on a fresh install, and
 * the shape of the bug is worth keeping written down.
 *
 * The shell decides whether to force the setup screen by asking the host once, on mount,
 * whether a certificate has been configured. The wizard then configures one — and nothing
 * told the shell. So finishing the wizard navigated to the case list, the shell re-rendered
 * with its months-old answer of "not configured yet", and redirected straight back to
 * "ברוכים הבאים · שלב 1 מתוך 3". Every route was gated the same way, so there was no way out
 * of the loop except restarting the application, and nothing on screen suggested that.
 *
 * A version counter rather than re-asking on every navigation: the check is two calls to the
 * local host, and running them on each route change would put a flicker between every screen
 * to catch a state that changes at most once a session.
 */
let generation = 0;
const listeners = new Set<() => void>();

/** Marks the setup state as having changed, so anything gating on it asks again. */
export function setupChanged(): void {
  generation++;
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

/** Re-renders and re-checks whenever {@link setupChanged} is called. */
export function useSetupGeneration(): number {
  return useSyncExternalStore(
    subscribe,
    () => generation,
    () => generation,
  );
}
