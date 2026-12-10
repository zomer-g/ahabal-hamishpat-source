import { useCallback, useEffect, useState } from "react";

import { api, type PortalIdentity } from "../lib/api";

/**
 * The identities this card can act as, as נט המשפט last listed them.
 *
 * Read from the stored snapshot, never live. Asking the portal costs a navigation and can
 * cost a PIN entry, which is not a price to pay every time a dropdown is drawn — so the
 * list is refreshed by an explicit action on the settings screen and served from disk
 * everywhere else.
 *
 * Empty until that has happened once. A picker with nothing in it has to say so rather
 * than look like a card with no identities.
 */
export function usePortalIdentities(): {
  identities: PortalIdentity[];
  collectedAt: string | null;
  reload: () => void;
} {
  const [identities, setIdentities] = useState<PortalIdentity[]>([]);
  const [collectedAt, setCollectedAt] = useState<string | null>(null);
  const [nonce, setNonce] = useState(0);

  const reload = useCallback(() => setNonce((n) => n + 1), []);

  useEffect(() => {
    let cancelled = false;

    api.portal
      .snapshot()
      .then((snapshot) => {
        if (cancelled || !snapshot) return;
        setIdentities(snapshot.identities ?? []);
        setCollectedAt(snapshot.identitiesCollectedAt ?? null);
      })
      // A screen that cannot reach the snapshot still works; it simply cannot offer the
      // names. The identity is an attribute of a case, not a precondition for listing one.
      .catch(() => undefined);

    return () => {
      cancelled = true;
    };
  }, [nonce]);

  return { identities, collectedAt, reload };
}
