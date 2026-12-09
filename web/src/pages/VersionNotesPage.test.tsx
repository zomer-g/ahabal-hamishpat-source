import { render, screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { describe, expect, it } from "vitest";

import VersionNotesPage from "./VersionNotesPage";
import { KIND_LABEL, releases } from "../changelog/changelog";

function show() {
  return render(
    <MemoryRouter>
      <VersionNotesPage />
    </MemoryRouter>,
  );
}

describe("מה השתנה בכל גרסה", () => {
  it("lists every version, newest first", () => {
    show();

    const headings = screen.getAllByRole("heading", { level: 2 }).map((h) => h.textContent);
    expect(headings).toEqual(releases.map((r) => `גרסה ${r.version}`));
  });

  it("says in words, for each version, whether it is fixes only or brings something new", () => {
    show();

    for (const release of releases) {
      const section = screen.getByRole("region", { name: `גרסה ${release.version}` });
      expect(within(section).getByText(KIND_LABEL[release.kind])).toBeInTheDocument();
      expect(within(section).getByText(release.summary)).toBeInTheDocument();
    }
  });

  it("separates what is new from what was fixed", () => {
    show();

    const mixed = releases.find(
      (r) => r.items.some((i) => i.type === "feature") && r.items.some((i) => i.type === "fix"),
    );
    if (!mixed) return;

    const section = screen.getByRole("region", { name: `גרסה ${mixed.version}` });
    expect(within(section).getByRole("heading", { name: "חדש" })).toBeInTheDocument();
    expect(within(section).getByRole("heading", { name: "תיקונים" })).toBeInTheDocument();
  });
});
