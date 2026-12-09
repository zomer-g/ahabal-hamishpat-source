import { render, screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { describe, expect, it } from "vitest";

import HelpPage from "./HelpPage";

function show() {
  return render(
    <MemoryRouter initialEntries={["/help"]}>
      <HelpPage />
    </MemoryRouter>,
  );
}

describe("עזרה", () => {
  it("has one page heading", () => {
    show();
    expect(screen.getAllByRole("heading", { level: 1 })).toHaveLength(1);
  });

  it("lists every section in the contents, and every entry leads to a section that exists", () => {
    show();

    const toc = screen.getByRole("navigation", { name: "תוכן העניינים" });
    const links = within(toc).getAllByRole("link");

    // Every section heading on the page, except the contents' own.
    const sections = screen
      .getAllByRole("heading", { level: 2 })
      .filter((h) => h.id !== "help-toc");

    expect(links.map((l) => l.textContent)).toEqual(sections.map((h) => h.textContent));

    for (const link of links) {
      // HashRouter-style address: the route, then the section in the route's own hash.
      const id = link.getAttribute("href")!.split("#").at(-1)!;
      expect(document.getElementById(id)?.tagName).toBe("H2");
    }
  });

  it("names each section region by its heading", () => {
    show();
    expect(screen.getByRole("region", { name: "כשמשהו לא עובד" })).toBeInTheDocument();
    expect(screen.getByRole("region", { name: "פרטיות ואבטחה" })).toBeInTheDocument();
  });
});
