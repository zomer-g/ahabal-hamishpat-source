import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { AppBanners } from "./AppBanners";
import type { SyncActivity } from "../hooks/useSyncStatus";
import type { AuthStatus } from "../lib/api";

const auth = vi.hoisted(() => ({
  current: null as AuthStatus | null,
  get: vi.fn(),
  signIn: vi.fn(),
}));

const sync = vi.hoisted(() => ({ current: { status: null, finished: 0 } as SyncActivity }));

vi.mock("../hooks/useCaseData", () => ({
  useCaseData: () => ({
    freshness: { kind: "none" },
    caseKey: null,
    refresh: vi.fn(),
    cancel: vi.fn(),
    snapshot: null,
    open: vi.fn(),
    clear: vi.fn(),
  }),
}));
vi.mock("../hooks/useSyncStatus", () => ({ useSyncStatus: () => sync.current }));
vi.mock("../lib/api", () => ({
  api: {
    updates: { get: () => Promise.resolve(null), cancel: vi.fn(), restart: vi.fn() },
    jobs: { cancel: vi.fn() },
    cases: { syncAll: vi.fn() },
    card: { status: () => Promise.resolve(null), unlock: vi.fn(), dismiss: vi.fn() },
    auth: { get: auth.get, signIn: auth.signIn },
  },
  CardError: class extends Error {},
  LockedError: class extends Error {},
}));

function authStatus(over: Partial<AuthStatus> = {}): AuthStatus {
  return {
    mode: "nationalId",
    setupComplete: true,
    runningMode: "nationalId",
    restartRequired: false,
    signedInAt: null,
    signingIn: false,
    session: null,
    signInRequired: false,
    lastSignIn: null,
    ...over,
  };
}

const signedIn = {
  state: "SignedIn",
  reason: "מחובר לנט המשפט בהזדהות לאומית.",
  landingRoot: "https://securesso.court.gov.il/Ngcs.Web.Secured/",
  checkedAt: "2026-09-13T09:40:00+03:00",
  signedIn: true,
};

function renderStrip() {
  return render(
    <MemoryRouter>
      <AppBanners />
    </MemoryRouter>,
  );
}

describe("the national-identity sign-in in the strip", () => {
  beforeEach(() => {
    auth.get.mockReset();
    auth.get.mockImplementation(() => Promise.resolve(auth.current));
    auth.signIn.mockReset();
    auth.signIn.mockResolvedValue({ started: true, signingIn: true, reason: null });
  });

  it("asks for a sign-in, and only the button opens the window", async () => {
    auth.current = authStatus();
    renderStrip();

    const button = await screen.findByRole("button", { name: "היכנסו" });
    expect(screen.getByText("לא מחוברים לנט המשפט")).toBeTruthy();

    // Being shown is not asking: nothing opened a window before the press.
    expect(auth.signIn).not.toHaveBeenCalled();

    await userEvent.setup().click(button);
    expect(auth.signIn).toHaveBeenCalledTimes(1);
  });

  it("says the sign-in expired, rather than that it never happened", async () => {
    auth.current = authStatus({ session: signedIn, signInRequired: true });
    renderStrip();

    expect(await screen.findByText("הכניסה לנט המשפט פגה")).toBeTruthy();
    expect(screen.getByRole("button", { name: "היכנסו" })).toBeTruthy();
  });

  it("says a window is open, and offers no second one", async () => {
    auth.current = authStatus({ signingIn: true });
    renderStrip();

    expect(await screen.findByText("חלון הכניסה לנט המשפט פתוח")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "היכנסו" })).toBeNull();
  });

  it("is silent once signed in", async () => {
    auth.current = authStatus({ session: signedIn });
    renderStrip();

    await vi.waitFor(() => expect(auth.get).toHaveBeenCalled());
    await Promise.resolve();

    expect(screen.queryByRole("button", { name: "היכנסו" })).toBeNull();
  });

  it("is silent in a card installation", async () => {
    auth.current = authStatus({ mode: "card", runningMode: "card" });
    renderStrip();

    await vi.waitFor(() => expect(auth.get).toHaveBeenCalled());
    await Promise.resolve();

    expect(screen.queryByRole("button", { name: "היכנסו" })).toBeNull();
    expect(screen.queryByText("לא מחוברים לנט המשפט")).toBeNull();
  });
});
