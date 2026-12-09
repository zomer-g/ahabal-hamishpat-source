import { useCallback, useEffect, useRef, useState } from "react";

import { CardError, LockedError, type LockedFeatureInfo } from "../lib/api";

export type AsyncState<T> =
  | { status: "idle" }
  | { status: "loading" }
  | { status: "ready"; data: T }
  | { status: "locked"; info: LockedFeatureInfo }
  | { status: "card"; message: string }
  | { status: "error"; message: string };

/**
 * Runs an API call and models its outcomes as distinct states.
 *
 * "locked" and "card" are separated from "error" deliberately. A locked service and a
 * missing smart card are not failures the user should read as a malfunction — one needs a
 * clear explanation, the other needs the card inserted. Collapsing all three into a
 * generic error is how a working application ends up looking broken.
 *
 * Nothing here auto-retries or times out on the user's behalf (SC 2.2.3): the first call
 * after a PIN entry can legitimately take half a minute.
 */
export function useApi<T>(call: () => Promise<T>, deps: unknown[] = []): {
  state: AsyncState<T>;
  reload: (options?: { quiet?: boolean }) => void;
} {
  const [state, setState] = useState<AsyncState<T>>({ status: "idle" });
  const [nonce, setNonce] = useState(0);

  // Guards against a slow response from a previous case overwriting the current one.
  const generation = useRef(0);

  /**
   * Whether the next run should keep what is on screen while it refetches.
   *
   * A ref, because it has to be read by the effect the nonce below triggers, and putting it
   * in state would queue a second render before the fetch even started.
   */
  const quiet = useRef(false);

  /**
   * Runs the call again.
   *
   * `quiet` is for a refresh nobody asked for — a sync finishing behind the screen, say.
   * Without it every background refresh replaced the case list with "טוען את רשימת
   * התיקים…" for as long as the read took, so a fetch-everything pass made the list
   * flicker through empty once per case.
   */
  const reload = useCallback((options?: { quiet?: boolean }) => {
    quiet.current = options?.quiet === true;
    setNonce((n) => n + 1);
  }, []);

  useEffect(() => {
    const mine = ++generation.current;
    let cancelled = false;

    if (!quiet.current) setState({ status: "loading" });
    quiet.current = false;

    call()
      .then((data) => {
        if (cancelled || mine !== generation.current) return;
        setState({ status: "ready", data });
      })
      .catch((error: unknown) => {
        if (cancelled || mine !== generation.current) return;

        if (error instanceof LockedError) setState({ status: "locked", info: error.info });
        else if (error instanceof CardError) setState({ status: "card", message: error.message });
        else if (error instanceof Error) setState({ status: "error", message: error.message });
        else setState({ status: "error", message: "אירעה תקלה בלתי צפויה." });
      });

    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [...deps, nonce]);

  return { state, reload };
}
