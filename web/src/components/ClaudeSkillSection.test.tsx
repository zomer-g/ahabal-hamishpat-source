import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";

import { ClaudeSkillSection } from "./ClaudeSkillSection";

const skill = vi.hoisted(() => ({ status: vi.fn(), install: vi.fn(), remove: vi.fn() }));

vi.mock("../lib/api", () => ({ api: { claudeSkill: skill } }));

const path = "C:/Users/x/.claude/skills/ahabal-case";

describe("the Claude skill section", () => {
  it("offers to install when it is not installed, and says where it went", async () => {
    skill.status.mockResolvedValueOnce({ state: "notInstalled", path, name: "ahabal-case" });
    skill.install.mockResolvedValueOnce({ state: "upToDate", path, name: "ahabal-case" });

    render(<ClaudeSkillSection />);

    await userEvent.click(await screen.findByRole("button", { name: "התקינו את הסקיל ב־Claude" }));

    expect(skill.install).toHaveBeenCalled();
    expect(await screen.findByText(/הסקיל מותקן ומעודכן/)).toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("הסקיל הותקן");
  });

  it("offers nothing to press over a folder it did not write, and says why", async () => {
    skill.status.mockResolvedValueOnce({ state: "notOurs", path, name: "ahabal-case" });

    render(<ClaudeSkillSection />);

    expect(await screen.findByText(/שלא הותקן מאהבל המשפט/)).toBeInTheDocument();
    expect(screen.queryByRole("button")).not.toBeInTheDocument();
  });

  it("says that the documents Claude reads are sent to Anthropic", async () => {
    skill.status.mockResolvedValueOnce({ state: "upToDate", path, name: "ahabal-case" });

    render(<ClaudeSkillSection />);

    expect(await screen.findByText(/נשלחים לשירות של Anthropic/)).toBeInTheDocument();
  });
});
