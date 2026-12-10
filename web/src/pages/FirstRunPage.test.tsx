import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { beforeEach, describe, expect, it, vi } from "vitest";

import FirstRunPage from "./FirstRunPage";

const auth = vi.hoisted(() => ({
  setMode: vi.fn(),
  signIn: vi.fn(),
}));

// Which installation the setup program recorded. Null is an install without it — the old zip,
// and every test written before the quick road existed.
const install = vi.hoisted(() => ({
  mode: null as "quick" | "custom" | null,
  // Null keeps the certificate store unanswered, which is what the older tests rely on.
  certificates: null as unknown[] | null,
}));

vi.mock("../lib/api", () => ({
  api: {
    setup: {
      appLocation: () => Promise.resolve({ isTemporary: false }),
      mode: () => Promise.resolve({ mode: install.mode }),
      // Never answers: the panels it feeds are not what these tests are about.
      dataLocation: () => new Promise(() => undefined),
    },
    auth: {
      get: () =>
        Promise.resolve({
          mode: null,
          setupComplete: false,
          runningMode: null,
          restartRequired: false,
          signedInAt: null,
          signingIn: false,
          session: null,
          signInRequired: false,
          lastSignIn: null,
        }),
      setMode: auth.setMode,
      signIn: auth.signIn,
    },
    certificates: () =>
      install.certificates ? Promise.resolve(install.certificates) : new Promise(() => undefined),
    settings: {
      get: () =>
        install.certificates
          ? Promise.resolve({ certificateThumbprint: null, userId: null, lawyerName: null })
          : new Promise(() => undefined),
    },
  },
}));

function renderWizard() {
  return render(
    <MemoryRouter>
      <FirstRunPage />
    </MemoryRouter>,
  );
}

async function toModeStep() {
  const user = userEvent.setup();
  renderWizard();
  await user.click(await screen.findByRole("button", { name: "המשך" }));
  await screen.findByRole("heading", { name: "איך תתחברו לנט המשפט?" });
  return user;
}

describe("choosing how to reach נט המשפט", () => {
  beforeEach(() => {
    install.mode = null;
    install.certificates = null;
    auth.setMode.mockReset();
    auth.setMode.mockImplementation((mode: string) =>
      Promise.resolve({ mode, setupComplete: false, restartRequired: false }),
    );
  });

  it("asks before the card step, with the card chosen", async () => {
    await toModeStep();

    const card = screen.getByRole("radio", { name: /כרטיס חכם/ }) as HTMLInputElement;
    expect(card.checked).toBe(true);
  });

  it("goes on to the card when the card is kept", async () => {
    const user = await toModeStep();

    await user.click(screen.getByRole("button", { name: "המשך" }));

    expect(auth.setMode).toHaveBeenCalledWith("card");
    expect(await screen.findByRole("heading", { name: "הכרטיס החכם" })).toBeTruthy();
  });

  it("will not take national identity until its cost has been read and agreed to", async () => {
    const user = await toModeStep();

    await user.click(screen.getByRole("radio", { name: /הזדהות לאומית בלבד/ }));

    // The cost is on screen, in words, before anything can be pressed.
    expect(screen.getByText(/נשמרים כתמונות של עמודים/)).toBeTruthy();
    expect(screen.getByText(/אין הליכים/)).toBeTruthy();

    const next = screen.getByRole("button", { name: "המשך" }) as HTMLButtonElement;
    expect(next.disabled).toBe(true);

    await user.click(screen.getByRole("checkbox", { name: /קראתי/ }));
    expect(next.disabled).toBe(false);

    await user.click(next);

    expect(auth.setMode).toHaveBeenCalledWith("nationalId");
    expect(await screen.findByRole("heading", { name: "כניסה בהזדהות לאומית" })).toBeTruthy();

    // Arriving at the step does not open the window. Only its button does.
    expect(auth.signIn).not.toHaveBeenCalled();
  });

  it("says so, and stops, when the choice can only take effect after a restart", async () => {
    const user = await toModeStep();
    auth.setMode.mockResolvedValue({ mode: "nationalId", setupComplete: false, restartRequired: true });

    await user.click(screen.getByRole("radio", { name: /הזדהות לאומית בלבד/ }));
    await user.click(screen.getByRole("checkbox", { name: /קראתי/ }));
    await user.click(screen.getByRole("button", { name: "המשך" }));

    expect(await screen.findByText(/סגרו את התוכנה ופתחו אותה מחדש/)).toBeTruthy();
    expect(screen.queryByRole("heading", { name: "כניסה בהזדהות לאומית" })).toBeNull();
  });
});

describe("the quick installation", () => {
  beforeEach(() => {
    install.mode = "quick";
    auth.setMode.mockReset();
    auth.setMode.mockImplementation((mode: string) =>
      Promise.resolve({ mode, setupComplete: false, restartRequired: false }),
    );
  });

  it("starts at the card, two steps from the cases, with the locations taken as they are", async () => {
    renderWizard();

    await screen.findByRole("heading", { name: "הכרטיס החכם" });
    expect(screen.getByText("שלב 1 מתוך 2")).toBeTruthy();
    expect(screen.queryByRole("heading", { name: "ברוכים הבאים לאהבל המשפט" })).toBeNull();
  });

  it("joins the longer road, with its cost, for a lawyer without a card", async () => {
    install.certificates = [];
    const user = userEvent.setup();
    renderWizard();

    await user.click(
      await screen.findByRole("button", { name: "אין לי כרטיס — התחברות בהזדהות לאומית" }),
    );

    await screen.findByRole("heading", { name: "איך תתחברו לנט המשפט?" });
    // Counted along the road it has joined: the choice, the sign-in, the scan.
    expect(screen.getByText("שלב 1 מתוך 3")).toBeTruthy();
    install.certificates = null;
  });
});
