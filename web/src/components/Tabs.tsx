import { useId, useRef, type ReactNode } from "react";

export interface TabDefinition {
  id: string;
  label: string;
  /** Marks a tab whose service is blocked, so the label can carry a lock affordance. */
  locked?: boolean;
}

/**
 * An ARIA tablist with a roving tabindex.
 *
 * The keyboard model is the standard one and matters here because SC 2.1.3 allows no
 * exceptions: the tab strip is a single tab stop, arrows move between tabs, Home and End
 * jump to the ends. Arrow direction is flipped for RTL — in a right-to-left strip the
 * left arrow moves to the *next* tab, which is what a Hebrew reader expects.
 *
 * Selection follows focus, and panels are rendered eagerly by the caller only for the
 * active tab, so arrowing across the strip never fires a network call per tab.
 */
export function Tabs({
  tabs,
  active,
  onChange,
  children,
}: {
  tabs: TabDefinition[];
  active: string;
  onChange: (id: string) => void;
  children: ReactNode;
}) {
  const strip = useRef<HTMLDivElement>(null);
  // A prefix per instance. Each open case is a tab of the application with its own copy of
  // this strip, and "tab-documents" twice in one document points every aria-controls at
  // whichever case happened to be opened first.
  const prefix = useId();

  function focusTab(index: number) {
    const wrapped = (index + tabs.length) % tabs.length;
    onChange(tabs[wrapped].id);
    strip.current?.querySelectorAll<HTMLButtonElement>("[role='tab']")[wrapped]?.focus();
  }

  function onKeyDown(event: React.KeyboardEvent) {
    const current = tabs.findIndex((t) => t.id === active);

    switch (event.key) {
      // RTL: ArrowLeft advances, ArrowRight goes back.
      case "ArrowLeft":
        focusTab(current + 1);
        break;
      case "ArrowRight":
        focusTab(current - 1);
        break;
      case "Home":
        focusTab(0);
        break;
      case "End":
        focusTab(tabs.length - 1);
        break;
      default:
        return;
    }
    event.preventDefault();
  }

  return (
    <>
      <div className="tablist" role="tablist" ref={strip} onKeyDown={onKeyDown}>
        {tabs.map((tab) => {
          const selected = tab.id === active;
          return (
            <button
              key={tab.id}
              type="button"
              role="tab"
              id={`${prefix}tab-${tab.id}`}
              aria-selected={selected}
              aria-controls={`${prefix}panel-${tab.id}`}
              // Roving tabindex: only the selected tab is in the tab order.
              tabIndex={selected ? 0 : -1}
              className={selected ? "tab is-selected" : "tab"}
              onClick={() => onChange(tab.id)}
            >
              {tab.label}
              {tab.locked && (
                <>
                  {" "}
                  <span aria-hidden="true">🔒</span>
                  <span className="sr-only">(טרם זמין)</span>
                </>
              )}
            </button>
          );
        })}
      </div>

      <div
        role="tabpanel"
        id={`${prefix}panel-${active}`}
        aria-labelledby={`${prefix}tab-${active}`}
        // Focusable so a screen-reader user can reach panel content that has no
        // interactive elements of its own.
        tabIndex={0}
        className="tabpanel"
      >
        {children}
      </div>
    </>
  );
}
