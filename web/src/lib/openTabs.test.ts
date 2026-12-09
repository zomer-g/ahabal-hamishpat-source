import { describe, expect, it } from "vitest";

import {
  afterClosing,
  afterClosingFamily,
  arrive,
  fallbackTitle,
  families,
  tabKeyOf,
  type TabLocation,
} from "./openTabs";

const at = (pathname: string, search = ""): TabLocation => ({ pathname, search, hash: "" });

describe("which addresses are tabs", () => {
  it("makes one tab of a case, whichever of its sub-tabs is chosen", () => {
    expect(tabKeyOf("/cases/12345-05-2026")).toBe("case:12345-05-2026");
    expect(tabKeyOf("/cases/12345-05-2026", "?tab=hearings")).toBe("case:12345-05-2026");
  });

  it("gives every document, attachment and portal document its own tab", () => {
    expect(tabKeyOf("/cases/1-1-2026/doc/7")).toBe("doc:1-1-2026/7");
    expect(tabKeyOf("/cases/1-1-2026/doc/7/attachment/2")).toBe("attachment:1-1-2026/7/2");
    expect(tabKeyOf("/cases/1-1-2026/portal-doc", "?key=a")).not.toBe(
      tabKeyOf("/cases/1-1-2026/portal-doc", "?key=b"),
    );
  });

  it("leaves the list, the calendar and settings on the main screen", () => {
    for (const path of ["/", "/calendar", "/watched", "/settings", "/help", "/cases"]) {
      expect(tabKeyOf(path)).toBeNull();
    }
  });
});

describe("opening and closing", () => {
  it("adds a tab once and remembers where in it the reader was", () => {
    const one = arrive([], at("/cases/1-1-2026"));
    expect(one).toHaveLength(1);

    const again = arrive(one, at("/cases/1-1-2026", "?tab=hearings"));
    expect(again).toHaveLength(1);
    expect(again[0].location.search).toBe("?tab=hearings");
  });

  it("returns the same list when nothing changed, so storing it cannot loop", () => {
    const tabs = arrive([], at("/cases/1-1-2026"));
    expect(arrive(tabs, at("/cases/1-1-2026"))).toBe(tabs);
    expect(arrive(tabs, at("/calendar"))).toBe(tabs);
  });

  it("goes to the neighbour when the tab on screen is closed, and nowhere when it was alone", () => {
    let tabs = arrive([], at("/cases/1-1-2026"));
    tabs = arrive(tabs, at("/cases/2-2-2026"));
    tabs = arrive(tabs, at("/cases/3-3-2026"));

    expect(afterClosing(tabs, "case:2-2-2026")?.pathname).toBe("/cases/3-3-2026");
    expect(afterClosing(tabs, "case:3-3-2026")?.pathname).toBe("/cases/2-2-2026");
    expect(afterClosing(tabs.slice(0, 1), "case:1-1-2026")).toBeNull();
  });

  it("names a tab by its case number, two-digit year, until the page names it", () => {
    expect(fallbackTitle("case:12345-05-2026")).toBe("תיק 12345-05-26");
    // A document's own tab sits under its case, which already names it.
    expect(fallbackTitle("doc:12345-05-2026/7")).toBe("מסמך");
  });
});

describe("families", () => {
  it("puts a document beside its case, not at the end of the strip", () => {
    let tabs = arrive([], at("/cases/1-1-2026"));
    tabs = arrive(tabs, at("/cases/2-2-2026"));
    tabs = arrive(tabs, at("/cases/1-1-2026/doc/7"));

    expect(tabs.map((t) => t.key)).toEqual(["case:1-1-2026", "doc:1-1-2026/7", "case:2-2-2026"]);
  });

  it("puts a case ahead of documents of it that were opened before it", () => {
    let tabs = arrive([], at("/cases/1-1-2026/doc/7"));
    tabs = arrive(tabs, at("/cases/1-1-2026"));

    const [family] = families(tabs);
    expect(family.head?.key).toBe("case:1-1-2026");
    expect(family.members.map((t) => t.key)).toEqual(["doc:1-1-2026/7"]);
  });

  it("keeps a watched case apart from the lawyer's own case of the same number", () => {
    let tabs = arrive([], at("/cases/1-1-2026"));
    tabs = arrive(tabs, at("/watched/1-1-2026"));

    expect(families(tabs)).toHaveLength(2);
  });

  it("goes to the next family when a whole family is closed", () => {
    let tabs = arrive([], at("/cases/1-1-2026"));
    tabs = arrive(tabs, at("/cases/1-1-2026/doc/7"));
    tabs = arrive(tabs, at("/cases/2-2-2026"));

    expect(afterClosingFamily(tabs, "case:1-1-2026")?.pathname).toBe("/cases/2-2-2026");
    expect(afterClosingFamily(tabs, "case:2-2-2026")?.pathname).toBe("/cases/1-1-2026/doc/7");
  });
});
