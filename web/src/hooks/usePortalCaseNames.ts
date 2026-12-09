import { useEffect, useState } from "react";

import { api, type PortalCase } from "../lib/api";

/**
 * Reduces a case number to what identifies it.
 *
 * The portal prints the case type into the same field — "80001-05-26 עת״מ" — and the
 * application keys cases by number alone, sometimes with a four-digit year. Comparing them
 * as written never matches, and the name would silently never appear.
 */
export function coreNumber(value: string): string {
  return (value.match(/\d{1,6}-\d{2}-\d{2,4}/)?.[0] ?? value).replace(
    /-(\d{2})(\d{2})$/,
    "-$2",
  );
}

/**
 * What נט המשפט calls each of the lawyer's cases, keyed by bare case number.
 *
 * The API has no field for a case name — it returns a case's contents and never its title —
 * so this is the only source for the one thing a lawyer actually recognises. A list showing
 * "תיק 80001-05-26" and nothing else asks them to remember which case that is.
 *
 * Reads the stored snapshot only. Opening a list must never reach out to נט המשפט: the
 * portal rate-limits, and its route costs a PIN entry.
 */
export function usePortalCaseNames(): Map<string, PortalCase> {
  const [names, setNames] = useState<Map<string, PortalCase>>(new Map());

  useEffect(() => {
    let cancelled = false;

    api.portal
      .snapshot()
      .then((snapshot) => {
        if (cancelled || !snapshot?.cases) return;
        setNames(new Map(snapshot.cases.map((c) => [coreNumber(c.caseNumber), c])));
      })
      // A list that cannot reach the snapshot still has every case number it needs. The
      // name is an improvement on the number, never a precondition for showing it.
      .catch(() => undefined);

    return () => {
      cancelled = true;
    };
  }, []);

  return names;
}
