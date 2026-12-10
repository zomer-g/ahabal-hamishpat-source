import type { ReactNode } from "react";

import type { LockedFeatureInfo } from "../lib/api";

/**
 * The panel shown where a locked service would have been.
 *
 * The point is that a blocked capability never fails silently and never looks like a bug.
 * It says what the feature would do, why it is unavailable in plain Hebrew, and what the
 * user can do instead. Four of the nine API operations are in this state, including
 * document submission and live hearings, so this panel carries real weight.
 */
export function LockedFeature({
  title,
  whatItWouldDo,
  fallback,
  info,
}: {
  title: string;
  whatItWouldDo: string;
  fallback?: ReactNode;
  info?: LockedFeatureInfo;
}) {
  return (
    <section className="notice notice-locked prose" aria-labelledby="locked-heading">
      <h2 id="locked-heading">{title} — טרם זמין</h2>
      <p>{whatItWouldDo}</p>
      <p>
        השירות בנט המשפט דוחה כל בקשה שנשלחת אליו, כולל בקשות תקינות, בשגיאה{" "}
        <bdi className="num">2627</bdi>. אנחנו בודקים שני מסלולים במקביל: חתימה דיגיטלית על
        גוף הבקשה, ורישום מול הנהלת בתי המשפט. ברגע שאחד מהם ייפתר, היכולת תידלק כאן מעצמה.
      </p>
      {info?.service && (
        <p className="text-muted">
          שירות: <bdi className="num">{info.service}</bdi>
          {info.operation && (
            <>
              {" · "}פעולה: <bdi className="num">{info.operation}</bdi>
            </>
          )}
        </p>
      )}
      {fallback && <div className="notice-fallback">{fallback}</div>}
    </section>
  );
}

/**
 * The state for a query that succeeded and matched nothing.
 *
 * Kept visually distinct from an error on purpose: the server's 1868 means "there is
 * nothing here yet", which is a perfectly healthy state for a new case. Showing it as a
 * failure would make working software look broken.
 */
export function EmptyState({ children }: { children: ReactNode }) {
  return (
    <p className="empty-state" role="status">
      {children}
    </p>
  );
}

export function ErrorState({ children }: { children: ReactNode }) {
  return (
    // assertive, not polite: an error the user must act on should interrupt.
    <p className="error-state" role="alert">
      {children}
    </p>
  );
}

/**
 * A loading state with no spinner animation and no timeout.
 *
 * The first call after a PIN entry legitimately takes 15-30 seconds. SC 2.2.3 forbids
 * time limits, so nothing here counts down or gives up on the user's behalf; the message
 * says what is happening and the caller supplies a cancel control.
 */
export function LoadingState({ children }: { children: ReactNode }) {
  return (
    <p className="loading-state" role="status" aria-live="polite">
      {children}
    </p>
  );
}
