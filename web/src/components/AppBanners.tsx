import type { ReactNode } from "react";
import { useLocation } from "react-router-dom";

import { useCardBanner } from "./CardBanner";
import { compactSync, useCaseStrip, useSyncStatusStrip } from "./FreshnessBanner";
import { useSignInBanner } from "./SignInBanner";
import { useUpdateBanner } from "./UpdateBanner";
import { useVersionNotesBand } from "./VersionNotesBand";
import { useSyncStatus } from "../hooks/useSyncStatus";

/**
 * One row of the strip, described rather than rendered.
 *
 * Each band answers for itself whether it has anything to say and in what words; only
 * `AppBanners` decides which of them gets the row. Returning a description instead of markup
 * is what makes that possible — a band that rendered its own `<Banner>` could only be shown
 * or not shown, never weighed against the others.
 *
 * `tone` carries the colour and `mark` the glyph, and neither ever carries the meaning on
 * its own: every state's wording says what it is (SC 1.4.1).
 */
export interface BannerContent {
  tone: "local" | "working" | "done" | "failed";
  mark: string;
  spin?: boolean;
  /**
   * "off" for a band nobody is waiting on.
   *
   * The background sweep ticks through every document of every case, and announcing each
   * step would interrupt a screen-reader user continuously about work they did not ask for
   * and cannot act on.
   */
  live?: "polite" | "off";
  text: ReactNode;
  actions?: ReactNode;
}

/**
 * The strip under the navigation — **exactly one row, always**.
 *
 * There are three things that can want to speak from up here, they grew one at a time, and
 * nothing ever decided between them. The result was up to three stacked rows, in the order
 * they happened to be written, two of which could name *different cases at the same time* —
 * one about the case last opened, one about the case a background pass had reached — while
 * the reader was looking at a list containing neither.
 *
 * Fixing the order helped and was not enough: three rows are still three things to read
 * before the screen begins, and the one that matters is whichever the reader does not scan
 * to. So the row is singular now, and it is won by scope, widest first:
 *
 *   1. The application  — an update being fetched, or waiting to install. It concerns the
 *                         whole program rather than anything on screen, it is rare, and it
 *                         is the one row that must never be missed or scrolled past. It is
 *                         also the one obligation this program owes for reaching a server
 *                         nobody asked it to reach, so it cannot be crowded out.
 *   2. This screen      — how current the case in front of you is. Only on that case's own
 *                         screen; see useCaseStrip.
 *   3. The tracked list — what is syncing, what has not been brought back, and when the last
 *                         sync finished. The answer when nothing more specific applies.
 *
 * Losing the row is not the same as being silenced. When the update band wins, the sync
 * appends itself to the end of that same row as a short token — because a lawyer watching a
 * sync should not have it disappear behind an unrelated download.
 */
export function AppBanners() {
  const { pathname } = useLocation();

  // Every band is asked on every render: they are hooks, and a conditional call would be a
  // different number of hooks between renders.
  const activity = useSyncStatus();
  const update = useUpdateBanner();
  const card = useCardBanner();
  const signIn = useSignInBanner();
  const versionNotes = useVersionNotesBand();
  const thisCase = useCaseStrip(pathname);
  const list = useSyncStatusStrip(activity);

  // The card asking for its code ranks second, above anything about a case: until it is
  // answered nothing on the list will move, so it is the reason every other row is stale.
  // The card merely being out ranks last — a row of its own only when nothing else has
  // anything to say, and otherwise a short token at the end of whichever row did win, so a
  // running check stays visible and the card's state is still never silent.
  //
  // What changed in the version just installed comes next. It is about the whole program,
  // it is said once, and it has to rank above the list band — which nearly always has
  // something to say, and would otherwise keep a one-time note from ever being seen.
  //
  // A national-identity sign-in that is wanted ranks with the card's code, for the same
  // reason. The two never compete: an installation has one or the other, and the other
  // band is silent.
  //
  // A failed update check is the one exception to the update's first place. It cannot be
  // dismissed, so above the card's code it hid the only button that asks for the code — and
  // a check fails whenever the feed is unreachable or its manifest has expired, which would
  // stop every installation from syncing at once. It steps down below the code and the
  // sign-in, and while it is down there it is said as a token at the end of the row, so a
  // channel that has stopped working still never looks like one with nothing to report.
  const updateFailed = update?.tone === "failed" ? update : null;
  const updateLive = updateFailed ? null : update;
  const chosen =
    updateLive ??
    card.action ??
    signIn ??
    updateFailed ??
    versionNotes ??
    thisCase ??
    list ??
    card.fallback;
  if (!chosen) return null;

  // Only when the widest band took the row. Below that the sync either *is* the row or is
  // already described by the case band, and a token repeating it would say it twice.
  const suffix = chosen === update ? compactSync(activity) : null;
  const cardNote = chosen === card.action || chosen === card.fallback ? null : card.note;
  const updateNote = updateFailed && chosen !== updateFailed ? <>{" · "}בדיקת העדכון נכשלה</> : null;

  return (
    <Banner
      tone={chosen.tone}
      mark={chosen.mark}
      spin={chosen.spin}
      live={chosen.live}
      actions={chosen.actions}
    >
      {chosen.text}
      {suffix}
      {cardNote}
      {updateNote}
    </Banner>
  );
}

/**
 * The row itself.
 *
 * Shared so the bands cannot drift apart. Before this each wrote its own markup, and they
 * disagreed about where actions sit and how a second action behaves — two buttons with an
 * automatic margin each end up pushed apart by the free space between them rather than
 * sitting together at the end.
 */
export function Banner({
  tone,
  mark,
  spin = false,
  live = "polite",
  children,
  actions,
}: {
  tone: BannerContent["tone"];
  mark: string;
  spin?: boolean;
  live?: "polite" | "off";
  children: ReactNode;
  actions?: ReactNode;
}) {
  return (
    <div
      className={`freshness is-${tone}`}
      role={live === "off" ? undefined : "status"}
      aria-live={live}
    >
      <span className={`freshness-dot${spin ? " freshness-spin" : ""}`} aria-hidden="true">
        {mark}
      </span>
      <span className="freshness-text">{children}</span>
      {actions && <span className="freshness-actions">{actions}</span>}
    </div>
  );
}
