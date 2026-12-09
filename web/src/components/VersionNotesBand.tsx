import { useEffect, useState } from "react";
import { Link } from "react-router-dom";

import type { BannerContent } from "./AppBanners";
import { KIND_LABEL, entryFor } from "../changelog/changelog";
import { api, type UpdateSnapshot } from "../lib/api";

/**
 * Once, after an update: which version this is now, and what came with it.
 *
 * The server decides whether it is owed (`releaseNotesPending`) — an installation that has
 * just been updated, as opposed to one that was installed fresh and has nothing to compare
 * against — and this band only says it. Read once when the application opens rather than
 * polled: the version cannot change without a restart.
 *
 * It goes away on either button, and the server remembers that, so it is said once per
 * version rather than on every launch until someone finds the button.
 */
export function useVersionNotesBand(): BannerContent | null {
  const [snapshot, setSnapshot] = useState<UpdateSnapshot | null>(null);
  const [closed, setClosed] = useState(false);

  useEffect(() => {
    let cancelled = false;

    api.updates
      .get()
      .then((next) => {
        if (!cancelled) setSnapshot(next);
      })
      .catch(() => {
        // Not being able to ask is not a reason to say anything here.
      });

    return () => {
      cancelled = true;
    };
  }, []);

  if (closed || !snapshot?.releaseNotesPending) return null;

  const entry = entryFor(snapshot.currentVersion);
  if (!entry) return null;

  async function close() {
    setClosed(true);
    try {
      await api.updates.releaseNotesSeen();
    } catch {
      // Shown again on the next launch, which is the harmless way to fail.
    }
  }

  return {
    tone: "done",
    mark: "✓",
    actions: (
      <>
        <Link className="freshness-action" to="/versions" onClick={() => void close()}>
          מה השתנה
        </Link>
        <button type="button" className="freshness-action" onClick={() => void close()}>
          הבנתי
        </button>
      </>
    ),
    text: (
      <>
        <strong>
          עודכן לגרסה <bdi className="num">{entry.version}</bdi>
        </strong>
        {" · "}
        {KIND_LABEL[entry.kind]}
        {" · "}
        {entry.summary}
      </>
    ),
  };
}
