import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type ReactNode,
} from "react";
import { Link, useLocation, useNavigate, type Location } from "react-router-dom";

import {
  afterClosing,
  afterClosingFamily,
  arrive,
  families,
  familyHref,
  familyOf,
  fallbackTitle,
  hrefOf,
  restoreTabs,
  restoreTitles,
  storeTabs,
  storeTitles,
  tabKeyOf,
  type OpenTab,
  type TabLocation,
} from "../lib/openTabs";

/** What a page inside a tab may ask of it. Null outside any tab — on the main screen. */
interface TabValue {
  key: string;
  /** True while this tab is the one on screen. */
  active: boolean;
  setTitle: (key: string, title: string) => void;
}

const TabContext = createContext<TabValue | null>(null);

/**
 * Whether the page calling it is the one on screen.
 *
 * Every open tab stays mounted, so that returning to one finds it as it was left. Anything a
 * page does on behalf of "the case in front of the reader" — telling the shared case data
 * which case that is, above all — has to wait until it is in front of them.
 */
export function useTabActive(): boolean {
  return useContext(TabContext)?.active ?? true;
}

/**
 * Names the tab the calling page is in. Pages pass what they know as they learn it: a case
 * number first, נט המשפט's name for the case once it has been read.
 */
export function useTabTitle(title: string | null | undefined): void {
  const tab = useContext(TabContext);
  const setTitle = tab?.setTitle;
  const key = tab?.key;

  useEffect(() => {
    if (setTitle && key && title) setTitle(key, title);
  }, [setTitle, key, title]);
}

/** The main screen's own name, for the first tab in the strip. */
const MAIN_LABELS: [string, string][] = [
  ["/calendar", "יומן"],
  ["/watched", "תיקים במעקב"],
  ["/settings", "הגדרות"],
  ["/help", "עזרה"],
  ["/versions", "מה השתנה"],
  ["/how-it-works", "איך זה עובד"],
  ["/accessibility", "הצהרת נגישות"],
  ["/setup", "הגדרה ראשונית"],
];

function mainLabel(pathname: string): string {
  return MAIN_LABELS.find(([prefix]) => pathname.startsWith(prefix))?.[1] ?? "התיקים שלי";
}

function toTabLocation(location: Location | TabLocation): TabLocation {
  return { pathname: location.pathname, search: location.search, hash: location.hash };
}

export interface OpenTabsState {
  tabs: OpenTab[];
  titles: Record<string, string>;
  /** The tab on screen, or null when it is the main screen. */
  activeKey: string | null;
  /** Where the main screen was left, for the first tab and for returning to it. */
  main: TabLocation;
  close: (key: string) => void;
  /** Closes a case and everything opened from it. */
  closeFamily: (family: string) => void;
  setTitle: (key: string, title: string) => void;
}

/**
 * The open tabs, kept in step with the address.
 *
 * Arriving at a case or a document opens its tab, or brings it forward; arriving anywhere
 * else is the main screen. The strip and the views read the same state, so they live in
 * different parts of the page — the strip under the navigation, the views in the main area.
 */
export function useOpenTabs(): OpenTabsState {
  const location = useLocation();
  const navigate = useNavigate();

  const [stored, setStored] = useState<OpenTab[]>(() => restoreTabs());
  const [titles, setTitles] = useState<Record<string, string>>(() => restoreTitles());

  // Derived during render rather than in an effect. A tab opened by a click has to be in the
  // list on the very render that shows it: drawing the page somewhere else first and moving
  // it into its tab a frame later would mount it twice, and every case would read its files
  // from disk twice for each opening.
  //
  // Except for a tab that has just been closed. The router applies a navigation as a
  // transition, so closing the tab on screen renders once with the tab gone and the address
  // still on it — and arriving there would reopen it, nameless, beside where it was.
  const closingKeys = useRef(new Set<string>());
  const here = tabKeyOf(location.pathname, location.search);
  const tabs = useMemo(
    () => (here && closingKeys.current.has(here) ? stored : arrive(stored, toTabLocation(location))),
    [stored, location, here],
  );

  // Once the address has moved on, a closed tab may be opened again like any other.
  useEffect(() => {
    for (const key of closingKeys.current) if (key !== here) closingKeys.current.delete(key);
  }, [here]);

  useEffect(() => {
    if (tabs !== stored) setStored(tabs);
  }, [tabs, stored]);

  useEffect(() => storeTabs(tabs), [tabs]);
  useEffect(() => storeTitles(titles), [titles]);

  const activeKey = here && closingKeys.current.has(here) ? null : here;

  const mainRef = useRef<TabLocation>({ pathname: "/", search: "", hash: "" });
  // Only an address that is no tab at all. While a closed tab's address is still current, the
  // view is the main screen but the address is not its own — taking it would send the first
  // tab, "התיקים שלי", to the document that was just closed.
  if (here === null) mainRef.current = toTabLocation(location);
  const main = mainRef.current;

  const setTitle = useCallback((key: string, title: string) => {
    setTitles((current) => (current[key] === title ? current : { ...current, [key]: title }));
  }, []);

  const close = useCallback(
    (key: string) => {
      if (key === activeKey) {
        closingKeys.current.add(key);
        navigate(hrefOf(afterClosing(tabs, key) ?? mainRef.current));
      }
      setStored((current) => current.filter((t) => t.key !== key));
      setTitles((current) => {
        const rest = { ...current };
        delete rest[key];
        return rest;
      });
    },
    [activeKey, navigate, tabs],
  );

  const closeFamily = useCallback(
    (family: string) => {
      const closing = tabs.filter((t) => familyOf(t.key) === family).map((t) => t.key);

      if (activeKey && closing.includes(activeKey)) {
        closingKeys.current.add(activeKey);
        navigate(hrefOf(afterClosingFamily(tabs, family) ?? mainRef.current));
      }
      setStored((current) => current.filter((t) => familyOf(t.key) !== family));
      setTitles((current) => {
        const rest = { ...current };
        for (const key of closing) delete rest[key];
        return rest;
      });
    },
    [activeKey, navigate, tabs],
  );

  useScrollPerView(activeKey);
  useBackgroundOpen(setStored, setTitles);

  return { tabs, titles, activeKey, main, close, closeFamily, setTitle };
}

/**
 * The main screen and every open tab, each drawn by `render` at the location it should show.
 *
 * The one on screen gets the router's live location; the others get the location they were
 * left at, and are hidden. Nothing is unmounted by switching, so a case's sub-tab, an
 * expanded panel or a half-typed search are where the reader left them.
 */
export function OpenTabViews({
  state,
  render,
}: {
  state: OpenTabsState;
  render: (location: Location | TabLocation) => ReactNode;
}) {
  const location = useLocation();
  const { tabs, activeKey, main, setTitle } = state;

  return (
    <>
      <div hidden={activeKey !== null}>{render(activeKey === null ? location : main)}</div>

      {tabs.map((tab) => {
        const active = tab.key === activeKey;
        return (
          <TabContext.Provider key={tab.key} value={{ key: tab.key, active, setTitle }}>
            <div hidden={!active}>{render(active ? location : tab.location)}</div>
          </TabContext.Provider>
        );
      })}
    </>
  );
}

/**
 * The strip of open tabs, under the navigation.
 *
 * Links and buttons in a list rather than an ARIA tablist. These are places, each with its
 * own address — the case list, a case, a document — and a link that says where it goes is
 * what they are. A tablist would promise panels that arrow keys switch between, and would
 * take the close buttons out of the tab order to do it.
 */
export function OpenTabStrip({ state }: { state: OpenTabsState }) {
  const { tabs, titles, activeKey, main, close: onClose, closeFamily } = state;
  if (tabs.length === 0) return null;

  return (
    <nav className="open-tabs" aria-label="לשוניות פתוחות">
      <ul className="container open-tabs-list">
        <li className={activeKey === null ? "open-tab is-active is-main" : "open-tab is-main"}>
          <Link to={hrefOf(main)} aria-current={activeKey === null ? "page" : undefined}>
            {mainLabel(main.pathname)}
          </Link>
        </li>

        {families(tabs).map(({ family, head, members }) => {
          const caseTitle = head
            ? (titles[head.key] ?? fallbackTitle(head.key))
            : fallbackTitle(family);

          // A lone case is a tab like any other; a family is a framed group, the case first
          // and what was opened from it beside it. The frame is a border, not a colour, so the
          // grouping survives being seen without one (SC 1.4.1), and the group is named for a
          // screen reader by the case it holds.
          return (
            <li key={family} className={members.length > 0 ? "open-tab-family" : "open-tab-single"}>
              <ul role="group" aria-label={caseTitle} className="open-tab-family-list">
                {head ? (
                  <TabItem
                    tab={head}
                    title={caseTitle}
                    active={head.key === activeKey}
                    head
                    closeLabel={
                      members.length > 0
                        ? `סגרו את התיק ואת ${members.length === 1 ? "המסמך שנפתח" : `${members.length} המסמכים שנפתחו`} ממנו: ${caseTitle}`
                        : `סגרו את הלשונית: ${caseTitle}`
                    }
                    onClose={() => closeFamily(family)}
                  />
                ) : (
                  // The case itself is not open, but its documents are: its name still heads
                  // them, as a link that opens it.
                  <li className="open-tab-family-label">
                    <Link to={familyHref(family)}>{caseTitle}</Link>
                  </li>
                )}

                {members.map((tab) => {
                  const title = titles[tab.key] ?? fallbackTitle(tab.key);
                  return (
                    <TabItem
                      key={tab.key}
                      tab={tab}
                      title={title}
                      active={tab.key === activeKey}
                      closeLabel={`סגרו את הלשונית: ${title}`}
                      onClose={() => onClose(tab.key)}
                    />
                  );
                })}
              </ul>
            </li>
          );
        })}
      </ul>
    </nav>
  );
}

function TabItem({
  tab,
  title,
  active,
  head = false,
  closeLabel,
  onClose,
}: {
  tab: OpenTab;
  title: string;
  active: boolean;
  head?: boolean;
  closeLabel: string;
  onClose: () => void;
}) {
  return (
    <li className={["open-tab", active && "is-active", head && "is-head"].filter(Boolean).join(" ")}>
      <Link
        to={hrefOf(tab.location)}
        aria-current={active ? "page" : undefined}
        // The whole title on hover. The strip cuts long case names short, and a tab whose
        // name ends in "…" is one the reader cannot tell from its neighbour.
        title={title}
        onAuxClick={(event) => {
          // A middle click closes, as on a browser tab.
          if (event.button === 1) {
            event.preventDefault();
            onClose();
          }
        }}
      >
        <span className="open-tab-title">{title}</span>
      </Link>
      <button type="button" className="open-tab-close" aria-label={closeLabel} title={closeLabel} onClick={onClose}>
        <span aria-hidden="true">×</span>
      </button>
    </li>
  );
}

/**
 * Each view keeps its own scroll position.
 *
 * Without it, every switch would land at whatever height the previous tab was scrolled to —
 * the middle of a document's text, for a case that had been read from the top. Moving within
 * one view (from the case list to the calendar) still starts the new screen at the top.
 */
function useScrollPerView(activeKey: string | null) {
  const positions = useRef(new Map<string, number>());
  const view = activeKey ?? "main";
  const current = useRef(view);
  const { pathname } = useLocation();

  useEffect(() => {
    const record = () => positions.current.set(current.current, window.scrollY);
    window.addEventListener("scroll", record, { passive: true });
    return () => window.removeEventListener("scroll", record);
  }, []);

  useLayoutEffect(() => {
    if (current.current === view) {
      window.scrollTo(0, 0);
      return;
    }
    current.current = view;
    window.scrollTo(0, positions.current.get(view) ?? 0);
  }, [view, pathname]);
}

/**
 * Ctrl+click or middle-click on a case or a document opens it in a tab behind the one on
 * screen — the way several cases are opened at once, from the list, without leaving it.
 *
 * The host refuses new windows outright, so without this those clicks did nothing at all.
 */
function useBackgroundOpen(
  setStored: (update: (tabs: OpenTab[]) => OpenTab[]) => void,
  setTitles: (update: (titles: Record<string, string>) => Record<string, string>) => void,
) {
  useEffect(() => {
    function handle(event: MouseEvent) {
      const anchor = (event.target as Element | null)?.closest?.("a[href^='#/']");
      if (!anchor || anchor.closest(".open-tabs")) return;

      const url = new URL(anchor.getAttribute("href")!.slice(1), "http://local");
      const target = { pathname: url.pathname, search: url.search, hash: url.hash };
      const key = tabKeyOf(target.pathname, target.search);
      if (!key) return;

      // The link's own words name the tab until the page names it. A document page knows
      // only its number, and "מסמך 4001" in a strip of five documents tells them apart by
      // nothing a lawyer reads; the line it was opened from said what it is.
      const text = linkTitle(anchor.textContent);
      if (text) setTitles((titles) => (titles[key] ? titles : { ...titles, [key]: text }));

      const background = event.button === 1 || (event.button === 0 && (event.ctrlKey || event.metaKey));
      if (!background) return;

      event.preventDefault();
      event.stopPropagation();
      setStored((tabs) => arrive(tabs, target));
    }

    // Capture, so the router's own click handler never sees the click and navigates.
    document.addEventListener("click", handle, true);
    document.addEventListener("auxclick", handle, true);
    return () => {
      document.removeEventListener("click", handle, true);
      document.removeEventListener("auxclick", handle, true);
    };
  }, [setStored, setTitles]);
}

/** A link's text as a tab name: without the verb in front of it, and nothing generic. */
function linkTitle(text: string | null): string | null {
  const cleaned = (text ?? "")
    .replace(/\s+/g, " ")
    .replace(/^(פתח|פתחו)( את)? (המסמך|מסמך)\s*:?\s*/, "")
    .trim();
  return cleaned.length > 1 && !/^(פתח|פתחו)/.test(cleaned) ? cleaned : null;
}
