import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { DiagnosticsSettings } from "./DiagnosticsSettings";
import type { DiagnosticsState } from "../lib/api";

const diagnostics = vi.hoisted(() => ({
  status: vi.fn(),
  start: vi.fn(),
  stop: vi.fn(),
  open: vi.fn(),
}));

vi.mock("../lib/api", () => ({ api: { diagnostics } }));

function state(over: Partial<DiagnosticsState> = {}): DiagnosticsState {
  return {
    recording: false,
    startedAt: null,
    endsAt: null,
    file: null,
    folder: "C:\\Ahabal\\logs\\diagnostics",
    files: [],
    ...over,
  };
}

beforeEach(() => {
  for (const fn of Object.values(diagnostics)) fn.mockReset();
});

describe("יומן אבחון", () => {
  it("is off until the lawyer switches it on, and says what it never records", async () => {
    diagnostics.status.mockResolvedValue(state());
    render(<DiagnosticsSettings />);

    expect(await screen.findByText("ההקלטה כבויה.")).toBeInTheDocument();
    expect(screen.getByText(/קוד הכרטיס, שהתוכנה אינה יכולה לקרוא בכלל/)).toBeInTheDocument();
    expect(diagnostics.start).not.toHaveBeenCalled();
  });

  it("starts on the button, says when it ends on its own, and offers the file", async () => {
    diagnostics.status.mockResolvedValue(state());
    diagnostics.start.mockResolvedValue(
      state({
        recording: true,
        startedAt: "2026-11-04T10:00:00+02:00",
        endsAt: "2026-11-07T10:00:00+02:00",
        files: [
          {
            name: "ahabal-diagnostic-20261104-100000.log",
            path: "C:\\Ahabal\\logs\\diagnostics\\ahabal-diagnostic-20261104-100000.log",
            bytes: 2048,
            modified: "2026-11-04T10:00:00+02:00",
            current: true,
          },
        ],
      }),
    );
    render(<DiagnosticsSettings />);

    await userEvent.click(await screen.findByRole("button", { name: "התחילו להקליט" }));

    expect(diagnostics.start).toHaveBeenCalledTimes(1);
    expect(await screen.findByText("מקליט עכשיו")).toBeInTheDocument();
    expect(screen.getByText(/ייעצר מעצמו/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "הפסיקו את ההקלטה" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "הציגו את הקובץ בתיקייה" })).toBeInTheDocument();
  });
});
