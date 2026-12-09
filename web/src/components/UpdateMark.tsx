import { updateStatus, type CaseDocuments } from "../lib/freshness";

/**
 * How current one case is, on its card.
 *
 * A bordered chip carrying words, not a coloured dot. The colour repeats what the label
 * already says, so the mark survives being read aloud, printed, or seen by someone who
 * does not separate green from amber (SC 1.4.1) — and "טרם עודכן" is exactly the state a
 * lawyer must not mistake for "this case is empty".
 */
export function UpdateMark({
  lastSyncedAt,
  syncing = false,
  problem = null,
  syncEnabled = true,
  documents = null,
  downloading = false,
}: {
  lastSyncedAt: string | null | undefined;
  syncing?: boolean;
  /** Why the last attempt brought nothing back. Outranks the date when it is set. */
  problem?: string | null;
  /** False when automatic updating is off, so a never-fetched case does not read as waiting. */
  syncEnabled?: boolean;
  /** How many of the case's documents are on this machine. "עודכן" is not said over missing ones. */
  documents?: CaseDocuments | null;
  /** A background job is downloading this case's documents now. */
  downloading?: boolean;
}) {
  const status = updateStatus(
    lastSyncedAt,
    new Date(),
    syncing,
    problem,
    syncEnabled,
    documents,
    downloading,
  );

  return (
    <span className={`update-mark is-${status.state}`}>
      {status.label}
      {/* The mark's shape and fill say the same thing to everyone else; this says it to a
          screen reader, which cannot see either. */}
      <span className="sr-only"> — {status.meaning}</span>
    </span>
  );
}
