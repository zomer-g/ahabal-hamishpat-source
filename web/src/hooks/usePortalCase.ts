import { useEffect, useState } from "react";

import {
  api,
  type PortalCase,
  type PortalCaseDetail,
  type PortalHearing,
} from "../lib/api";

export interface PortalCaseData {
  entry: PortalCase | null;
  hearings: PortalHearing[];
  /** Hearings, pleas and motions for this case — the three the API refuses. */
  detail: PortalCaseDetail | null;
  notice: string | null;
}

/**
 * Strips a case number down to what identifies it.
 *
 * The portal prints the case type into the same column as the number — "80001-05-26 עת"מ"
 * — while the application keys cases by number alone. Comparing the two as written never
 * matches, and the case would show as having no portal data at all.
 */
function coreNumber(value: string): string {
  return (value.match(/\d{1,6}-\d{2}-\d{2,4}/)?.[0] ?? value).replace(
    /-(\d{2})(\d{2})$/,
    "-$2",
  );
}

/**
 * What the portal knows about one case.
 *
 * Reads the stored snapshot only — the same one the dashboard uses. Opening a case must
 * not reach out to נט המשפט: the portal rate-limits, and its route costs a PIN entry.
 */
/**
 * @param refreshedAt
 * Changes whenever a sync finishes, so the snapshot is read again.
 *
 * Without it this ran once, at mount, and never again — while the sync it was waiting for
 * ran in the background and wrote its results to disk. The screen kept showing what it had
 * read before that sync started, so a collection that worked perfectly appeared not to
 * have happened at all. The API half of this screen has always refreshed; the portal half
 * was simply never wired to.
 */
export function usePortalCase(display: string, refreshedAt: string | null): PortalCaseData {
  const [data, setData] = useState<PortalCaseData>({
    entry: null,
    hearings: [],
    detail: null,
    notice: null,
  });

  useEffect(() => {
    let cancelled = false;

    api.portal
      .snapshot()
      .then((snapshot) => {
        if (cancelled) return;

        const wanted = coreNumber(display);

        setData({
          entry: snapshot.cases.find((c) => coreNumber(c.caseNumber) === wanted) ?? null,
          hearings: snapshot.hearings.filter((h) => coreNumber(h.caseNumber) === wanted),
          detail: snapshot.caseDetails?.[wanted] ?? null,
          notice: snapshot.notice,
        });
      })
      // A case screen that cannot reach the portal snapshot still has everything the API
      // gave it. Silence here, rather than an error over content that is present.
      .catch(() => undefined);

    return () => {
      cancelled = true;
    };
  }, [display, refreshedAt]);

  return data;
}
