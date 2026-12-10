import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { describe, expect, it, vi } from "vitest";

import { NotificationsButton, NotificationsPanel } from "./NotificationsPanel";
import type { AppNotification, NotificationList } from "../lib/api";

function note(over: Partial<AppNotification> = {}): AppNotification {
  return {
    id: "n1",
    kind: "watchDecisions",
    createdAt: "2026-09-12T12:58:07+03:00",
    title: "6 החלטות חדשות בתיק במעקב",
    caseDisplay: "21001-08-21",
    caseName: "פלוני נ' אלמוני",
    route: "/watched/21001-08-2021",
    items: ["החלטה · 11/09/2026", "החלטה · 10/09/2026"],
    count: 6,
    readAt: null,
    ...over,
  };
}

function list(items: AppNotification[]): NotificationList {
  return { unread: items.filter((i) => i.readAt === null).length, items };
}

function renderPanel(props: Partial<Parameters<typeof NotificationsPanel>[0]> = {}) {
  const onClose = vi.fn();
  const onFollow = vi.fn();
  const onMarkRead = vi.fn().mockResolvedValue(undefined);

  render(
    <MemoryRouter>
      <NotificationsPanel
        list={list([note()])}
        open
        onClose={onClose}
        onFollow={onFollow}
        onMarkRead={onMarkRead}
        {...props}
      />
    </MemoryRouter>,
  );

  return { onClose, onFollow, onMarkRead };
}

describe("the notifications button", () => {
  it("says how many are unread in words, not only in a badge", () => {
    render(<NotificationsButton unread={3} open={false} onToggle={vi.fn()} />);

    const button = screen.getByRole("button", { name: "התראות 3 שלא נקראו" });
    expect(button).toHaveAttribute("aria-expanded", "false");
  });

  it("has nothing to count when everything has been read", () => {
    render(<NotificationsButton unread={0} open={false} onToggle={vi.fn()} />);
    expect(screen.getByRole("button", { name: "התראות" })).toBeInTheDocument();
  });
});

describe("the notifications panel", () => {
  it("takes focus when it opens, so a keyboard lands on what just appeared", () => {
    renderPanel();
    expect(screen.getByRole("heading", { name: /התראות/ })).toHaveFocus();
  });

  it("keeps what was announced, with the case it was about", () => {
    renderPanel();

    expect(screen.getByText("6 החלטות חדשות בתיק במעקב")).toBeInTheDocument();
    expect(screen.getByText("חדש")).toBeInTheDocument();
    expect(screen.getByText("החלטה · 11/09/2026")).toBeInTheDocument();
    // Six arrived and two lines are kept; the rest is said rather than silently dropped.
    expect(screen.getByText(/ועוד/)).toHaveTextContent("ועוד 4 בתוך התיק.");
    expect(screen.getByRole("link", { name: "פתחו את תיק 21001-08-21" })).toHaveAttribute(
      "href",
      "/watched/21001-08-2021",
    );
  });

  it("marks everything read only when asked", async () => {
    const { onMarkRead } = renderPanel();

    expect(onMarkRead).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole("button", { name: "סמנו הכול כנקרא" }));
    expect(onMarkRead).toHaveBeenCalledWith();
  });

  it("marks a notification read when it is followed", async () => {
    const { onMarkRead, onFollow } = renderPanel();

    await userEvent.click(screen.getByRole("link", { name: "פתחו את תיק 21001-08-21" }));

    expect(onMarkRead).toHaveBeenCalledWith("n1");
    expect(onFollow).toHaveBeenCalled();
  });

  it("keeps a read notification, without calling it new", () => {
    renderPanel({ list: list([note({ readAt: "2026-09-12T13:05:00+03:00" })]) });

    expect(screen.getByText("6 החלטות חדשות בתיק במעקב")).toBeInTheDocument();
    expect(screen.queryByText("חדש")).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "סמנו הכול כנקרא" })).toBeDisabled();
  });

  it("closes on Escape", async () => {
    const { onClose } = renderPanel();

    await userEvent.keyboard("{Escape}");
    expect(onClose).toHaveBeenCalled();
  });

  it("says why it is empty rather than showing nothing", () => {
    renderPanel({ list: list([]) });
    expect(screen.getByText(/אין עדיין התראות/)).toBeInTheDocument();
  });

  it("does not claim to be empty before it has been read", () => {
    renderPanel({ list: null });

    expect(screen.getByText("טוען התראות…")).toBeInTheDocument();
    expect(screen.queryByText(/אין עדיין התראות/)).not.toBeInTheDocument();
  });
});
