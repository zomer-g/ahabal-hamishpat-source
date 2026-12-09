import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import { Link } from "react-router-dom";

import type { BannerContent } from "./AppBanners";
import { api, type CardState } from "../lib/api";

/** What the card has to say, in the three shapes the strip can use it in. */
export interface CardBands {
  /**
   * A row that asks for something — the code — or says it is being asked for. Outranks
   * everything but an update.
   */
  action: BannerContent | null;
  /** A short token for the end of whichever row won, so the card's state is never silent. */
  note: ReactNode | null;
  /** The same fact as a whole row, for when no other band has anything to say. */
  fallback: BannerContent | null;
}

const NONE: CardBands = { action: null, note: null, fallback: null };

/**
 * The smart card, in the strip.
 *
 * The server looks at the reader once a minute and this reads what it saw. What it can lead
 * to is a single button, "הזינו קוד וסנכרנו", and that button is the only thing in the
 * application that opens the PIN dialogs from here: `docs/STATUS.md` §7 — a PIN is never
 * automatic — so the row *tells* the lawyer the code is wanted and leaves the asking to them.
 *
 * The card being out is not an error and is not drawn as one. The public cases go on being
 * checked without it, and the row says exactly that.
 */
export function useCardBanner(): CardBands {
  const [state, setState] = useState<CardState | null>(null);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);

  const poll = useCallback(async () => {
    try {
      setState(await api.card.status());
    } catch {
      // A local host that cannot be reached is reported elsewhere; this row keeps what it knew.
    }
  }, []);

  const saved = useRef(poll);
  saved.current = poll;

  // A loopback read of memory, so the tick costs nothing. Faster while the dialogs are open,
  // so the row stops saying "waiting for the code" as soon as it has been entered.
  const interval = busy || state?.unlocking ? 1000 : 5000;

  useEffect(() => {
    void saved.current();
    const timer = window.setInterval(() => void saved.current(), interval);
    return () => window.clearInterval(timer);
  }, [interval]);

  if (!state || !state.monitoring || !state.certificateConfigured) return NONE;

  async function unlock() {
    setBusy(true);
    setFailure(null);

    try {
      setState(await api.card.unlock());
    } catch (e) {
      setFailure(e instanceof Error ? e.message : "הכרטיס לא נפתח.");
    } finally {
      setBusy(false);
      void poll();
    }
  }

  async function dismiss() {
    try {
      setState(await api.card.dismiss());
    } catch {
      // The next poll says what is true.
    }
  }

  const unlockButton = (label: string) => (
    <button type="button" className="freshness-action" onClick={() => void unlock()}>
      {label}
    </button>
  );

  // ---- the dialogs are open ------------------------------------------------------------
  if (busy || state.unlocking) {
    return {
      ...NONE,
      action: {
        tone: "working",
        mark: "◐",
        spin: true,
        text: (
          <>
            <strong>ממתין להזנת קוד הכרטיס</strong>
            {state.courtUnlocked ? (
              <>{" · "}תופיע בקשה אחת, לאתר נט המשפט — ממשק בתי תוכנה כבר פתוח</>
            ) : (
              <>
                {" · "}יופיעו שתי בקשות, זו אחר זו — אחת לממשק בתי תוכנה ואחת לאתר נט המשפט.
                הסנכרון יתחיל אחרי הראשונה
              </>
            )}
          </>
        ),
      },
    };
  }

  const problem = failure ?? state.unlockProblem;

  // ---- the court's half is open, the site's is not -------------------------------------
  //
  // The cases are syncing from ממשק בתי תוכנה, so this is not "the card did not open". It says
  // which half is still closed and why, and its button asks only for that one: the first code
  // is not asked for again.
  if (state.needsUnlock && !state.dismissed && state.courtUnlocked) {
    return {
      ...NONE,
      action: {
        tone: "failed",
        mark: "!",
        actions: (
          <>
            {unlockButton("נסו שוב את אתר נט המשפט")}
            <button type="button" className="freshness-action" onClick={() => void dismiss()}>
              לא עכשיו
            </button>
          </>
        ),
        text: (
          <>
            <strong>התיקים מסתנכרנים מממשק בתי תוכנה</strong>
            {" · "}
            {problem ?? "אתר נט המשפט עדיין לא נפתח, ולכן שם התיק והדיונים לא יתעדכנו"}
          </>
        ),
      },
    };
  }

  // ---- the chosen card is in, and its code is wanted -----------------------------------
  if (state.needsUnlock && !state.dismissed) {
    return {
      ...NONE,
      action: {
        tone: problem ? "failed" : "local",
        mark: problem ? "!" : "◉",
        actions: (
          <>
            {/* When the fix is in settings — an ID number the certificate does not carry —
                "try again" alone would only bring the same row back. */}
            {state.unlockFixInSettings && (
              <Link className="freshness-action" to="/settings">
                להגדרות
              </Link>
            )}
            {unlockButton(problem ? "נסו שוב" : "הזינו קוד וסנכרנו")}
            <button type="button" className="freshness-action" onClick={() => void dismiss()}>
              לא עכשיו
            </button>
          </>
        ),
        text: (
          <>
            <strong>הכרטיס החכם מחובר</strong>
            {" · "}כדי לסנכרן את התיקים שלכם צריך להזין את קוד הכרטיס פעמיים
            {problem && (
              <>
                {" · "}
                {problem}
              </>
            )}
          </>
        ),
      },
    };
  }

  // ---- put aside with "לא עכשיו" -------------------------------------------------------
  if (state.needsUnlock) {
    return {
      action: null,
      note: <>{" · "}הכרטיס מחובר והקוד טרם הוזן</>,
      fallback: {
        tone: "local",
        mark: "◉",
        live: "off",
        actions: unlockButton("הזינו קוד וסנכרנו"),
        text: (
          <>
            <strong>הכרטיס מחובר והקוד טרם הוזן</strong>
            {" · "}התיקים שלכם לא יסונכרנו עד שיוזן
          </>
        ),
      },
    };
  }

  // ---- no card ----------------------------------------------------------------------------
  //
  // Not announced to a screen reader: it is the resting state of a machine whose card is in a
  // drawer, and a live region repeating it would be noise about nothing that changed.
  if (!state.cardInReader) {
    return {
      action: null,
      note: <>{" · "}הכרטיס אינו מחובר — נבדקים רק תיקים ציבוריים במעקב</>,
      fallback: {
        tone: "local",
        mark: "○",
        live: "off",
        text: (
          <>
            <strong>הכרטיס החכם אינו מחובר</strong>
            {" · "}התיקים שלכם יסונכרנו אחרי שיוכנס והקוד יוזן · תיקים ציבוריים במעקב ממשיכים
            להיבדק
          </>
        ),
      },
    };
  }

  // ---- a card, but not the one whose certificate was chosen ------------------------------
  if (!state.certificateOnCard) {
    return {
      action: null,
      note: <>{" · "}בקורא כרטיס אחר מזה שנבחר בהגדרות</>,
      fallback: {
        tone: "failed",
        mark: "!",
        live: "off",
        actions: (
          <Link className="freshness-action" to="/settings">
            להגדרות
          </Link>
        ),
        text: (
          <>
            <strong>בקורא יש כרטיס, אך לא זה שהתעודה שלו נבחרה</strong>
            {" · "}התיקים שלכם לא יסונכרנו איתו
          </>
        ),
      },
    };
  }

  // Open, and nothing to say about it: the sync reports itself.
  return NONE;
}
