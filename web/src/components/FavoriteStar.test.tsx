import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";

import { FavoriteStar } from "./FavoriteStar";

const setFavorite = vi.hoisted(() => vi.fn());

vi.mock("../lib/api", () => ({ api: { cases: { setFavorite } } }));

describe("the favourite star", () => {
  it("names its case and carries its state in aria-pressed, not only in its shape", () => {
    render(
      <FavoriteStar storageKey="56001-12-2022" caseLabel="תיק 56001-12-22" favorite={false} onChanged={() => {}} />,
    );

    const star = screen.getByRole("button", { name: "מועדף: תיק 56001-12-22" });
    expect(star).toHaveAttribute("aria-pressed", "false");
    expect(star).toHaveTextContent("☆");
  });

  it("marks the case and reports what the server stored", async () => {
    setFavorite.mockResolvedValueOnce({ favorite: true });
    const onChanged = vi.fn();

    render(
      <FavoriteStar storageKey="56001-12-2022" caseLabel="תיק 56001-12-22" favorite={false} onChanged={onChanged} />,
    );

    await userEvent.click(screen.getByRole("button", { name: /מועדף/ }));

    expect(setFavorite).toHaveBeenCalledWith("56001-12-2022", true);
    expect(onChanged).toHaveBeenCalledWith(true);
  });

  it("says so when the change could not be saved, rather than springing back in silence", async () => {
    setFavorite.mockRejectedValueOnce(new Error("התיק אינו ברשימת המעקב."));

    render(
      <FavoriteStar storageKey="x" caseLabel="תיק 1-01-26" favorite={true} onChanged={() => {}} />,
    );

    await userEvent.click(screen.getByRole("button", { name: /מועדף/ }));

    expect(await screen.findByRole("alert")).toHaveTextContent("התיק אינו ברשימת המעקב.");
  });
});
