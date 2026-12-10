import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { Banner } from "./AppBanners";
import { useVersionNotesBand } from "./VersionNotesBand";
import { KIND_LABEL, entryFor, releases } from "../changelog/changelog";
import { api, type UpdateSnapshot } from "../lib/api";

const snapshot = vi.hoisted(() => ({ current: null as Partial<UpdateSnapshot> | null }));

vi.mock("../lib/api", () => ({
  api: {
    updates: {
      get: vi.fn(() => Promise.resolve(snapshot.current)),
      releaseNotesSeen: vi.fn(() => Promise.resolve({ seen: true })),
    },
  },
  CardError: class extends Error {},
  LockedError: class extends Error {},
}));

const seen = vi.mocked(api.updates.releaseNotesSeen);

/** The band on its own, drawn the way the strip draws whichever band wins. */
function Strip() {
  const band = useVersionNotesBand();
  if (!band) return null;

  return (
    <Banner tone={band.tone} mark={band.mark} actions={band.actions}>
      {band.text}
    </Banner>
  );
}

function show() {
  return render(
    <MemoryRouter>
      <Strip />
    </MemoryRouter>,
  );
}

const latest = releases[0];

beforeEach(() => {
  seen.mockClear();
  snapshot.current = null;
});

/**
 * "What changed" is said once, after an update — not on a fresh install, and not on every launch.
 */
describe("what changed in the version just installed", () => {
  it("names the version, says in words whether it brings anything new, and summarises it", async () => {
    snapshot.current = { currentVersion: latest.version, releaseNotesPending: true };
    show();

    expect(await screen.findByText(latest.version)).toBeInTheDocument();
    expect(screen.getByText(new RegExp(KIND_LABEL[latest.kind]))).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "מה השתנה" })).toHaveAttribute("href", "/versions");
  });

  it("goes away when acknowledged, and tells the server so it is not said again", async () => {
    snapshot.current = { currentVersion: latest.version, releaseNotesPending: true };
    show();

    await userEvent.click(await screen.findByRole("button", { name: "הבנתי" }));

    expect(screen.queryByText(latest.version)).toBeNull();
    expect(seen).toHaveBeenCalledTimes(1);
  });

  it("says nothing when the server says nothing is owed — a fresh install has nothing to compare with", async () => {
    snapshot.current = { currentVersion: latest.version, releaseNotesPending: false };
    const { container } = show();

    // Given the promise a chance to settle before asserting silence.
    await Promise.resolve();
    await Promise.resolve();
    expect(container.querySelector(".freshness")).toBeNull();
  });

  it("says nothing about a version this build carries no entry for", async () => {
    snapshot.current = { currentVersion: "99.0.0", releaseNotesPending: true };
    const { container } = show();

    await Promise.resolve();
    await Promise.resolve();
    expect(container.querySelector(".freshness")).toBeNull();
  });
});

/**
 * The file every release is written into, and the rule each entry has to keep.
 */
describe("the change history", () => {
  it("marks a version as bringing something new exactly when one of its items is new", () => {
    for (const release of releases) {
      const hasFeature = release.items.some((i) => i.type === "feature");
      expect(release.kind, release.version).toBe(hasFeature ? "features" : "fixes");
    }
  });

  it("finds a version's own entry, and nothing for one it does not know", () => {
    expect(entryFor(latest.version)).toBe(latest);
    expect(entryFor("0.0.0")).toBeNull();
    expect(entryFor(null)).toBeNull();
  });
});
