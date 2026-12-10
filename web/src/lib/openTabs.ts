/**
 * Which addresses open as a tab of their own, and what a tab remembers.
 *
 * A case and every document opened from it each get a tab, so a lawyer can hold several
 * cases side by side, step out to the list, and come back to exactly where they were —
 * which tab of the case, which document — rather than closing one to find another.
 *
 * Kept free of React so the rules can be tested on their own.
 */

export interface TabLocation {
  pathname: string;
  search: string;
  hash: string;
}

export interface OpenTab {
  /** What makes two addresses the same tab. See {@link tabKeyOf}. */
  key: string;
  /** Where the tab was last, so returning to it lands there and not on its first screen. */
  location: TabLocation;
}

/**
 * The tab an address belongs to, or null when it belongs to the main screen.
 *
 * A case is one tab whatever is chosen inside it — its own sub-tabs live in `?tab=`, and
 * moving between them must not spawn a tab per click. A document is a tab per document, and
 * a document from נט המשפט's folders is identified by its query, because that is where its
 * identity is.
 */
export function tabKeyOf(pathname: string, search = ""): string | null {
  const parts = pathname.split("/").filter(Boolean).map(safeDecode);

  if (parts[0] === "cases" && parts[1]) {
    const caseKey = parts[1];
    if (parts.length === 2) return `case:${caseKey}`;
    if (parts[2] === "doc" && parts[3]) {
      return parts[4] === "attachment" && parts[5]
        ? `attachment:${caseKey}/${parts[3]}/${parts[5]}`
        : `doc:${caseKey}/${parts[3]}`;
    }
    if (parts[2] === "portal-doc") return `portal-doc:${caseKey}${search}`;
    // Anything else under a case (the old per-case calendar) redirects into the case.
    return null;
  }

  if (parts[0] === "watched" && parts[1]) {
    if (parts.length === 2) return `watched:${parts[1]}`;
    if (parts[2] === "decisions" && parts[3]) return `watched-doc:${parts[1]}/${parts[3]}`;
  }

  return null;
}

/**
 * The case a tab belongs to — its family in the strip.
 *
 * A case and the documents opened from it sit together, the case first, so that four open
 * decisions read as four decisions *of a case* rather than four tabs that each have to be
 * opened to find out whose they are. A watched case is a family of its own, apart from the
 * case of the same number in the lawyer's own list: they come from different sources.
 */
export function familyOf(key: string): string {
  const [kind, rest = ""] = splitOnce(key, ":");
  const caseKey = rest.split("/")[0].split("?")[0];
  return kind === "watched" || kind === "watched-doc" ? `watched:${caseKey}` : `case:${caseKey}`;
}

/** Whether the key is the case itself rather than something opened from it. */
export function isFamilyHead(key: string): boolean {
  return key.startsWith("case:") || key.startsWith("watched:");
}

/** Where a family's head tab would live, for a family whose case is not open. */
export function familyHref(family: string): string {
  const [kind, caseKey] = splitOnce(family, ":");
  return kind === "watched"
    ? `/watched/${encodeURIComponent(caseKey)}`
    : `/cases/${encodeURIComponent(caseKey)}`;
}

/** The tabs, in families: each family in the order it was first opened, its case first. */
export function families(tabs: OpenTab[]): { family: string; head: OpenTab | null; members: OpenTab[] }[] {
  const out = new Map<string, { family: string; head: OpenTab | null; members: OpenTab[] }>();
  for (const tab of tabs) {
    const family = familyOf(tab.key);
    const entry = out.get(family) ?? { family, head: null, members: [] };
    if (isFamilyHead(tab.key)) entry.head = tab;
    else entry.members.push(tab);
    out.set(family, entry);
  }
  return [...out.values()];
}

/** The tabs in the order the strip shows them. Closing goes to a neighbour in *this* order. */
export function inDisplayOrder(tabs: OpenTab[]): OpenTab[] {
  return families(tabs).flatMap((f) => (f.head ? [f.head, ...f.members] : f.members));
}

/** The case number a key carries, two-digit year, for a tab still waiting for its title. */
export function fallbackTitle(key: string): string {
  const [kind, rest = ""] = splitOnce(key, ":");
  const caseKey = rest.split("/")[0].split("?")[0];
  const display = caseKey.replace(/-(\d{2})(\d{2})$/, "-$2");

  switch (kind) {
    case "case":
    case "watched":
      return `תיק ${display}`;
    // Shown under the case's own tab, which already says whose it is.
    case "attachment":
      return "נספח";
    default:
      return "מסמך";
  }
}

/**
 * The tabs after the reader arrived at `location`.
 *
 * Returns the same array when nothing changed, so a caller can store the result on every
 * navigation without rendering in a loop.
 */
export function arrive(tabs: OpenTab[], location: TabLocation): OpenTab[] {
  const key = tabKeyOf(location.pathname, location.search);
  if (!key) return tabs;

  const index = tabs.findIndex((t) => t.key === key);

  // A new tab goes at the end, as a browser puts one opened from the address bar. Placing
  // it beside whichever tab opened it is the other convention, and it reorders a strip the
  // reader has already learned while they are looking at it.
  // In the order the strip shows, so a document opened from a case lands beside it rather
  // than at the far end of a row of other cases.
  if (index === -1) return inDisplayOrder([...tabs, { key, location }]);

  const current = tabs[index].location;
  if (
    current.pathname === location.pathname &&
    current.search === location.search &&
    current.hash === location.hash
  ) {
    return tabs;
  }

  const next = [...tabs];
  next[index] = { key, location };
  return next;
}

/**
 * Where to go when the tab being closed is the one on screen.
 *
 * The neighbour that slides into its place, as in a browser — the next one, or the previous
 * when it was last — and the main screen when it was the only one.
 */
export function afterClosing(tabs: OpenTab[], key: string): TabLocation | null {
  tabs = inDisplayOrder(tabs);
  const index = tabs.findIndex((t) => t.key === key);
  if (index === -1) return null;

  const neighbour = tabs[index + 1] ?? tabs[index - 1];
  return neighbour?.location ?? null;
}

/**
 * Where to go when a whole family is closed while one of its tabs is on screen: the next
 * family, or the previous one when it was last, and the main screen when it was alone.
 */
export function afterClosingFamily(tabs: OpenTab[], family: string): TabLocation | null {
  const ordered = inDisplayOrder(tabs);
  const first = ordered.findIndex((t) => familyOf(t.key) === family);
  if (first === -1) return null;

  const rest = ordered.filter((t) => familyOf(t.key) !== family);
  return (rest[first] ?? rest[first - 1])?.location ?? null;
}

export function hrefOf(location: TabLocation): string {
  return `${location.pathname}${location.search}${location.hash}`;
}

const STORED = "ahabal.open-tabs";

/**
 * The tabs that were open before the page was reloaded.
 *
 * Session storage, not local: what is kept is a list of court files the reader had open, and
 * reopening them unasked the next morning is a decision about what is on screen that was
 * never made. A reload — which WebView2 does after an update of the interface — is not that.
 */
export function restoreTabs(): OpenTab[] {
  try {
    const raw = window.sessionStorage.getItem(STORED);
    if (!raw) return [];
    const parsed = JSON.parse(raw) as unknown;
    if (!Array.isArray(parsed)) return [];

    return parsed.filter(
      (t): t is OpenTab =>
        typeof t?.key === "string" &&
        typeof t?.location?.pathname === "string" &&
        tabKeyOf(t.location.pathname, t.location.search ?? "") === t.key,
    );
  } catch {
    return [];
  }
}

export function storeTabs(tabs: OpenTab[]): void {
  try {
    window.sessionStorage.setItem(STORED, JSON.stringify(tabs));
  } catch {
    /* nothing to do; the tabs simply do not survive a reload */
  }
}

const STORED_TITLES = "ahabal.open-tab-titles";

/** The names the tabs were given, kept with them for the same reason and the same span. */
export function restoreTitles(): Record<string, string> {
  try {
    const parsed = JSON.parse(window.sessionStorage.getItem(STORED_TITLES) ?? "{}") as unknown;
    if (!parsed || typeof parsed !== "object") return {};
    return Object.fromEntries(
      Object.entries(parsed).filter(([, value]) => typeof value === "string"),
    ) as Record<string, string>;
  } catch {
    return {};
  }
}

export function storeTitles(titles: Record<string, string>): void {
  try {
    window.sessionStorage.setItem(STORED_TITLES, JSON.stringify(titles));
  } catch {
    /* nothing to do */
  }
}

function safeDecode(part: string): string {
  try {
    return decodeURIComponent(part);
  } catch {
    return part;
  }
}

function splitOnce(value: string, separator: string): [string, string] {
  const at = value.indexOf(separator);
  return at === -1 ? [value, ""] : [value.slice(0, at), value.slice(at + 1)];
}
