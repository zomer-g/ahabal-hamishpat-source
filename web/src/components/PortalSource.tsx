import { HDate } from "./Num";
import { SOURCE_NAMES } from "../lib/sources";

/**
 * Marks a value as having come from אתר נט המשפט rather than from the official interface.
 *
 * Both sources appear side by side in this application and they are not equivalent: one is
 * a contract, the other is a web page that can be redesigned without notice and whose data
 * we read by looking at it. A lawyer relying on a hearing date is entitled to know which of
 * the two told us, and when. The badge carries text, not only a colour, so it survives
 * being read aloud and being seen without colour perception (SC 1.4.1).
 */
export function PortalSource({
  at,
  compact = false,
}: {
  at?: string | null;
  /**
   * Drops the sentence around the source's name, for a list that repeats this on every row.
   *
   * Only the wording shortens. The source is still named on screen and the time is still
   * exact — a badge that said "נאסף" without saying by whom would be the one thing this
   * component exists to prevent — and a screen reader hears the full sentence either way.
   */
  compact?: boolean;
}) {
  return (
    <span className={compact ? "source-badge is-compact" : "source-badge"}>
      <span className="sr-only">מקור המידע: </span>
      {compact ? <span className="sr-only">נאסף מ</span> : "נאסף מ"}
      {SOURCE_NAMES.portal}
      {at && (
        <>
          {" · "}
          <HDate value={at} withTime />
        </>
      )}
    </span>
  );
}
