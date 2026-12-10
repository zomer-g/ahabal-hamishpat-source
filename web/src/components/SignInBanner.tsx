import { useCallback, useEffect, useRef, useState } from "react";

import type { BannerContent } from "./AppBanners";
import { api, type AuthStatus } from "../lib/api";

/**
 * The national-identity sign-in, in the strip — the card banner's counterpart for an
 * installation that has no card.
 *
 * Same rule as the card's code: the row *tells* the lawyer a sign-in is wanted, and the
 * button is the only thing that opens the window. A session that נט המשפט has ended stops
 * the sync and brings this row back; it never opens a window by itself.
 *
 * Silent in a card installation, and silent once signed in: the sync reports itself.
 */
export function useSignInBanner(): BannerContent | null {
  const [status, setStatus] = useState<AuthStatus | null>(null);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);

  const poll = useCallback(async () => {
    try {
      setStatus(await api.auth.get());
    } catch {
      // A local host that cannot be reached is reported elsewhere; this row keeps what it knew.
    }
  }, []);

  const saved = useRef(poll);
  saved.current = poll;

  // A loopback read of memory. Faster while the window is open, so the row stops saying
  // "the window is open" as soon as it has closed.
  const interval = busy || status?.signingIn ? 1000 : 5000;

  useEffect(() => {
    void saved.current();
    const timer = window.setInterval(() => void saved.current(), interval);
    return () => window.clearInterval(timer);
  }, [interval]);

  if (!status || status.runningMode !== "nationalId") return null;

  async function signIn() {
    setBusy(true);
    setFailure(null);

    try {
      await api.auth.signIn();
    } catch (e) {
      setFailure(e instanceof Error ? e.message : "חלון הכניסה לא נפתח.");
    } finally {
      setBusy(false);
      void poll();
    }
  }

  // ---- the window is open --------------------------------------------------------------
  if (status.signingIn) {
    return {
      tone: "working",
      mark: "◐",
      spin: true,
      text: (
        <>
          <strong>חלון הכניסה לנט המשפט פתוח</strong>
          {" · "}היכנסו בו בהזדהות לאומית — הוא ייסגר מעצמו בסיום
        </>
      ),
    };
  }

  if (status.session?.signedIn && !status.signInRequired) return null;

  // Why the last window did not count, when it closed without a session. Not repeated for a
  // session that simply ended: "the sign-in expired" already says everything there is.
  const why =
    failure ?? (status.session && !status.signInRequired ? status.session.reason : null);

  return {
    tone: failure ? "failed" : "local",
    mark: failure ? "!" : "◉",
    actions: (
      <button
        type="button"
        className="freshness-action"
        onClick={() => void signIn()}
        disabled={busy}
      >
        {failure ? "נסו שוב" : "היכנסו"}
      </button>
    ),
    text: (
      <>
        <strong>{status.signInRequired ? "הכניסה לנט המשפט פגה" : "לא מחוברים לנט המשפט"}</strong>
        {" · "}התיקים שלכם לא יסונכרנו עד שתיכנסו בהזדהות לאומית
        {why && (
          <>
            {" · "}
            {why}
          </>
        )}
      </>
    ),
  };
}
