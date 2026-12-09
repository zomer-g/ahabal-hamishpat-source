import data from "./changelog.json";

/**
 * What changed in each version, as the lawyer is told it.
 *
 * One file, written before every release and bundled into the build, so the version a machine
 * is running always carries its own account of itself — including a build that never reached
 * the release host. scripts/release.ps1 refuses to publish a version with no entry here, and
 * derives the update window's notes from it; see CLAUDE.md "שחרור גרסה".
 */
export type ReleaseKind = "fixes" | "features";

export interface ReleaseItem {
  type: "fix" | "feature";
  text: string;
}

export interface ReleaseEntry {
  version: string;
  /** yyyy-MM-dd, the day it was released. */
  date: string;
  /**
   * "features" as soon as one item is a feature; "fixes" only when every item is a fix.
   *
   * Said in words wherever it is shown (SC 1.4.1): a colour that means "new" is a colour a
   * screen reader never announces.
   */
  kind: ReleaseKind;
  /** One or two sentences in the lawyer's terms, not the commit's. */
  summary: string;
  items: ReleaseItem[];
}

/** Newest first, as the file holds them. */
export const releases: ReleaseEntry[] = (data as unknown as { releases: ReleaseEntry[] }).releases;

export const KIND_LABEL: Record<ReleaseKind, string> = {
  fixes: "תיקוני באגים בלבד",
  features: "כולל יכולות חדשות",
};

/** The entry for one version, or null when this build carries none for it. */
export function entryFor(version: string | null | undefined): ReleaseEntry | null {
  if (!version) return null;
  return releases.find((r) => r.version === version) ?? null;
}

/** dd.MM.yyyy from the file's yyyy-MM-dd, without reading it through a time zone. */
export function releaseDate(entry: ReleaseEntry): string {
  const [year, month, day] = entry.date.split("-");
  return year && month && day ? `${day}.${month}.${year}` : entry.date;
}
