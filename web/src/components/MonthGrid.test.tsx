import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { describe, expect, it, vi } from "vitest";

import { MonthGrid } from "./MonthGrid";
import { dayKey } from "../lib/calendar";
import type { Hearing } from "../lib/api";

/**
 * The calendar grid's keyboard model, tested rather than assumed.
 *
 * SC 2.1.3 Keyboard (No Exception) is a AAA criterion with no escape hatch, and a
 * composite grid widget is the single easiest place in this app to get it wrong. Clicking
 * through the running app cannot prove roving tabindex or arrow semantics; this can.
 */

function hearingOn(date: Date, id: string): Hearing {
  return {
    id,
    source: "protocol",
    startsAt: date.toISOString(),
    timeIsApproximate: true,
    sittingType: { code: null, label: null, display: "—", isKnown: false },
    judge: null,
    documentId: null,
    caseStorageKey: "12345-05-2026",
  };
}

/** Wraps the grid with the focus state its parent would own. */
function Harness({
  start,
  hearings = new Map<string, Hearing[]>(),
  onOpenDay = vi.fn(),
}: {
  start: Date;
  hearings?: Map<string, Hearing[]>;
  onOpenDay?: (d: Date) => void;
}) {
  const [focused, setFocused] = useState(start);
  return (
    <MonthGrid
      anchor={focused}
      focusedDay={focused}
      hearingsByDay={hearings}
      onFocusDay={setFocused}
      onOpenDay={onOpenDay}
    />
  );
}

const MAY_15_2026 = new Date(2026, 4, 15); // a Friday

function focusedCell(): HTMLElement {
  const cell = document.querySelector<HTMLElement>('[role="gridcell"][tabindex="0"]');
  if (!cell) throw new Error("no cell holds the roving tabindex");
  return cell;
}

describe("MonthGrid keyboard model", () => {
  it("exposes exactly one tab stop for the whole grid", () => {
    render(<Harness start={MAY_15_2026} />);

    // 42 cells, one tab stop. Without a roving tabindex a keyboard user would have to
    // press Tab 42 times to get past a single month.
    expect(screen.getAllByRole("gridcell")).toHaveLength(42);
    expect(document.querySelectorAll('[role="gridcell"][tabindex="0"]')).toHaveLength(1);
    expect(focusedCell()).toHaveAttribute("data-day", dayKey(MAY_15_2026));
  });

  it("moves forward in time on ArrowLeft, because the grid is RTL", async () => {
    const user = userEvent.setup();
    render(<Harness start={MAY_15_2026} />);
    focusedCell().focus();

    // In a right-to-left grid the next day sits to the left. Mapping ArrowLeft to
    // "previous" would move the highlight in the opposite direction to the key.
    await user.keyboard("{ArrowLeft}");
    expect(focusedCell()).toHaveAttribute("data-day", "2026-05-16");

    await user.keyboard("{ArrowRight}");
    expect(focusedCell()).toHaveAttribute("data-day", "2026-05-15");
  });

  it("moves by a week on ArrowUp and ArrowDown", async () => {
    const user = userEvent.setup();
    render(<Harness start={MAY_15_2026} />);
    focusedCell().focus();

    await user.keyboard("{ArrowDown}");
    expect(focusedCell()).toHaveAttribute("data-day", "2026-05-22");

    await user.keyboard("{ArrowUp}{ArrowUp}");
    expect(focusedCell()).toHaveAttribute("data-day", "2026-05-08");
  });

  it("jumps to the week bounds on Home and End", async () => {
    const user = userEvent.setup();
    render(<Harness start={MAY_15_2026} />);
    focusedCell().focus();

    // The Israeli week runs Sunday to Saturday.
    await user.keyboard("{Home}");
    expect(focusedCell()).toHaveAttribute("data-day", "2026-05-10"); // Sunday

    await user.keyboard("{End}");
    expect(focusedCell()).toHaveAttribute("data-day", "2026-05-16"); // Saturday
  });

  it("pages by month, and by year with Shift", async () => {
    const user = userEvent.setup();
    render(<Harness start={MAY_15_2026} />);
    focusedCell().focus();

    await user.keyboard("{PageDown}");
    expect(focusedCell()).toHaveAttribute("data-day", "2026-06-15");

    await user.keyboard("{PageUp}");
    expect(focusedCell()).toHaveAttribute("data-day", "2026-05-15");

    await user.keyboard("{Shift>}{PageDown}{/Shift}");
    expect(focusedCell()).toHaveAttribute("data-day", "2027-05-15");
  });

  it("does not skip a month when paging from a 31st", async () => {
    const user = userEvent.setup();
    render(<Harness start={new Date(2026, 2, 31)} />); // 31 March
    focusedCell().focus();

    // Naive month arithmetic lands on 31 April, which rolls over to May and makes
    // "next month" silently skip April. Clamping to the month's last day is the fix —
    // and it must not throw the day away, which is the opposite bug.
    await user.keyboard("{PageDown}");
    expect(focusedCell()).toHaveAttribute("data-day", "2026-04-30");
  });

  it("returns to today on T", async () => {
    const user = userEvent.setup();
    render(<Harness start={new Date(2020, 0, 1)} />);
    focusedCell().focus();

    await user.keyboard("t");
    expect(focusedCell()).toHaveAttribute("data-day", dayKey(new Date()));
  });

  it("opens the focused day on Enter and on Space", async () => {
    const user = userEvent.setup();
    const onOpenDay = vi.fn();
    render(<Harness start={MAY_15_2026} onOpenDay={onOpenDay} />);
    focusedCell().focus();

    await user.keyboard("{Enter}");
    expect(onOpenDay).toHaveBeenCalledTimes(1);

    await user.keyboard(" ");
    expect(onOpenDay).toHaveBeenCalledTimes(2);
  });
});

describe("MonthGrid accessible names", () => {
  it("names each cell with the full date and hearing count", () => {
    const hearings = new Map<string, Hearing[]>([
      ["2026-05-15", [hearingOn(MAY_15_2026, "a"), hearingOn(MAY_15_2026, "b")]],
      ["2026-05-16", [hearingOn(new Date(2026, 4, 16), "c")]],
    ]);
    render(<Harness start={MAY_15_2026} hearings={hearings} />);

    // A screen-reader user arrowing across the grid hears only this. "15" on its own
    // says nothing about which month, which day of the week, or whether anything is on.
    expect(screen.getByLabelText(/15 במאי 2026, 2 דיונים/)).toBeInTheDocument();
    expect(screen.getByLabelText(/16 במאי 2026, דיון אחד/)).toBeInTheDocument();
    expect(screen.getByLabelText(/17 במאי 2026, אין דיונים/)).toBeInTheDocument();
  });

  it("keeps a stable 42-cell grid so it does not resize between months", async () => {
    const user = userEvent.setup();
    render(<Harness start={new Date(2026, 1, 15)} />); // February, five-week month
    expect(screen.getAllByRole("gridcell")).toHaveLength(42);

    focusedCell().focus();
    await user.keyboard("{PageDown}");
    expect(screen.getAllByRole("gridcell")).toHaveLength(42);
  });
});
