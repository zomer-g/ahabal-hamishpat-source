import { renderHook, act } from "@testing-library/react";
import { describe, expect, it } from "vitest";

import { setupChanged, useSetupGeneration } from "./setupGate";

/**
 * The loop a fresh install could not get out of.
 *
 * The shell asks the host once, on mount, whether setup is needed. The wizard then does the
 * setup — and nothing told the shell. So finishing navigated to the case list, the shell
 * re-rendered holding its pre-setup answer, and redirected back to "שלב 1 מתוך 3". Every
 * route was gated the same way, so the only exit was restarting the application, and nothing
 * on screen said so.
 *
 * These pin the one property that closes it: leaving the wizard makes anything gating on the
 * setup state ask again.
 */
describe("the setup gate", () => {
  it("re-renders whatever is gating on it when the wizard reports a change", () => {
    const { result } = renderHook(() => useSetupGeneration());
    const before = result.current;

    act(() => setupChanged());

    expect(result.current).not.toBe(before);
  });

  it("keeps moving, so a second pass through the wizard is noticed too", () => {
    // A counter rather than a boolean, deliberately: someone who skips setup, changes their
    // mind and opens it again from settings has to be re-checked a second time.
    const { result } = renderHook(() => useSetupGeneration());
    const start = result.current;

    act(() => setupChanged());
    act(() => setupChanged());

    expect(result.current).toBe(start + 2);
  });

  it("holds steady while nothing has changed", () => {
    // The counterpart, and the reason this is not simply a re-check on every navigation:
    // that would put two host calls and a flicker between every screen, to catch a state
    // that changes at most once a session.
    const { result, rerender } = renderHook(() => useSetupGeneration());
    const before = result.current;

    rerender();
    rerender();

    expect(result.current).toBe(before);
  });

  it("tells every listener, not just the newest one", () => {
    // Two hooks: the shell's gate and anything else that comes to depend on it. An
    // implementation that kept a single callback would leave the older one stale — which is
    // the same bug again, one layer down.
    const first = renderHook(() => useSetupGeneration());
    const second = renderHook(() => useSetupGeneration());

    act(() => setupChanged());

    expect(first.result.current).toBe(second.result.current);
  });
});
