import { useEffect, useRef, useState } from "react";
import { NavLink, Navigate, Route, Routes, useLocation, useParams, type Location } from "react-router-dom";

import { AppBanners } from "./components/AppBanners";
import { NotificationsButton, NotificationsPanel } from "./components/NotificationsPanel";
import { OpenTabStrip, OpenTabViews, useOpenTabs } from "./components/OpenTabs";
import { CaseDataProvider } from "./hooks/useCaseData";
import { useNotifications } from "./hooks/useNotifications";
import AttachmentPage from "./pages/AttachmentPage";
import CalendarPage from "./pages/CalendarPage";
import CaseDetailPage from "./pages/CaseDetailPage";
import DocumentPage from "./pages/DocumentPage";
import FirstRunPage, { firstRunWasSettled } from "./pages/FirstRunPage";
import HelpPage from "./pages/HelpPage";
import HomePage from "./pages/HomePage";
import HowItWorksPage from "./pages/HowItWorksPage";
import PortalDocumentPage from "./pages/PortalDocumentPage";
import SettingsPage from "./pages/SettingsPage";
import SubmitPage from "./pages/SubmitPage";
import WatchedCasePage from "./pages/WatchedCasePage";
import WatchedDocumentPage from "./pages/WatchedDocumentPage";
import VersionNotesPage from "./pages/VersionNotesPage";
import WatchedPage from "./pages/WatchedPage";
import AccessibilityPage from "./pages/AccessibilityPage";
import { api } from "./lib/api";
import { useSetupGeneration } from "./lib/setupGate";

/**
 * Three items, each of them somewhere a lawyer goes on purpose.
 *
 * There were four: לוח בקרה, תיקים, הגשת מסמך, הגדרות. The first two showed the same cases
 * in two shapes and are now one screen, and "הגשת מסמך" always led to a "טרם זמין" page —
 * a permanent menu entry that apologises teaches the reader that the menu is not to be
 * trusted, so it lives inside the case it applies to until the capability exists.
 *
 * "יומן" took its place because "when am I next in court" is the question this application
 * is asked most, and it used to be two clicks inside whichever case happened to hold the
 * answer.
 */
const NAV = [
  { to: "/", label: "התיקים שלי", end: true },
  { to: "/calendar", label: "יומן", end: false },
  // Its own item rather than a section of the case list. What is read there needs a card and
  // an identity and holds the whole court file; what is read here needs neither and holds
  // only what was published. Mixing them would blur the one distinction that matters.
  { to: "/watched", label: "תיקים במעקב", end: false },
  { to: "/settings", label: "הגדרות", end: false },
  // Last, where a reader looks for it. One page that explains every step, process and
  // option, rather than an explanation scattered across the screens that use them.
  { to: "/help", label: "עזרה", end: false },
];

export default function App() {
  return (
    <CaseDataProvider>
      <Shell />
    </CaseDataProvider>
  );
}

/**
 * Whether the application has been set up on this machine.
 *
 * Nothing works without a certificate — every call to נט המשפט is authenticated with it —
 * so an unconfigured install landing on a case list is landing on a permanently empty
 * screen with no indication of why. Demo mode is exempt: it has no card by definition, and
 * walking someone through choosing a certificate this process will never use would be a
 * setup wizard for a setting that does nothing.
 */
function useNeedsSetup(): boolean | null {
  const [needed, setNeeded] = useState<boolean | null>(null);

  // Re-asked whenever the wizard says it has changed something. Without this the answer was
  // fixed at mount: the wizard would save a certificate, navigate to the case list, and be
  // sent straight back to step 1 by a shell still holding the answer from before setup ran.
  // The loop had no exit but restarting the application. See lib/setupGate.
  const generation = useSetupGeneration();

  useEffect(() => {
    let cancelled = false;

    // Back to "not known yet" before asking again, and this is the half that actually closed
    // the loop. Re-asking alone was not enough, because the answer arrives asynchronously and
    // the redirect does not wait for it: the wizard called navigate("/"), the shell
    // re-rendered still holding `true` from before setup, and `<Navigate to="/setup">` fired
    // in that same frame. By the time the fresh answer came back as `false`, the reader was
    // already on /setup — which renders the wizard perfectly happily, so nothing sent them
    // back. The bounce was a race, not a stale value.
    //
    // Null means unknown, and unknown must never redirect.
    setNeeded(null);

    Promise.all([api.settings.get(), api.health()])
      .then(([settings, health]) => {
        if (cancelled) return;
        // The server says whether this installation's way in is set up. "A certificate exists"
        // was the whole answer while the card was the only way in; national identity has none.
        // An older host that does not send the field falls back to the certificate.
        const setUp = health.setupComplete ?? Boolean(settings.certificateThumbprint);
        setNeeded(!health.demo && !setUp && !firstRunWasSettled());
      })
      // A host that cannot be reached is not an unconfigured one, and sending someone to a
      // setup screen that also cannot reach the host would only hide the real problem.
      .catch(() => {
        if (!cancelled) setNeeded(false);
      });

    return () => {
      cancelled = true;
    };
  }, [generation]);

  return needed;
}

/** Screens that stay reachable before setup, because they are how it gets unstuck. */
const ALWAYS_OPEN = ["/setup", "/settings", "/help", "/how-it-works", "/accessibility"];

function Shell() {
  const { pathname } = useLocation();
  const main = useRef<HTMLDivElement>(null);
  const firstRender = useRef(true);
  const needsSetup = useNeedsSetup();
  const openTabs = useOpenTabs();

  // The notifications panel. Held here because its button lives in the navigation and the
  // panel under the strip, and the two have to agree about whether it is open.
  const notifications = useNotifications();
  const [alertsOpen, setAlertsOpen] = useState(false);
  const alertsButton = useRef<HTMLButtonElement>(null);

  // Going somewhere else closes it. The panel is about the moment it was opened in, not a
  // layer that follows the reader from screen to screen.
  useEffect(() => {
    setAlertsOpen(false);
  }, [pathname]);

  // SC 2.4.3: closing returns focus to the button that opened it, rather than dropping it at
  // the top of the document.
  function closeAlerts() {
    setAlertsOpen(false);
    alertsButton.current?.focus();
  }

  function toggleAlerts() {
    if (alertsOpen) {
      closeAlerts();
      return;
    }

    setAlertsOpen(true);
    void notifications.reload();
  }

  // SC 2.4.3 / 3.2.5: on every navigation, move focus to the top of the new view so a
  // keyboard or screen-reader user lands where the new content starts rather than
  // keeping focus on the link they just left. preventScroll keeps the browser from
  // fighting the scroll position, which the tabs restore per view — see useOpenTabs.
  useEffect(() => {
    if (firstRender.current) {
      firstRender.current = false;
      return;
    }
    main.current?.focus({ preventScroll: true });
  }, [pathname]);

  return (
    <>
      <a className="skip-link" href="#main-content">
        דלג לתוכן הראשי
      </a>

      <header className="app-header">
        <nav className="navbar" aria-label="ניווט ראשי">
          <div className="container navbar-inner">
            <NavLink to="/" className="brand">
              אהבל המשפט
            </NavLink>
            {/*
              A class, not an inline style. The page's own CSP is style-src 'self', so the
              browser refused this rule and the navigation stacked vertically — a layout
              bug with no error anywhere except the console, in the one element every
              screen shows.
            */}
            <ul className="nav-links">
              {NAV.map((item) => (
                <li key={item.to}>
                  <NavLink
                    to={item.to}
                    end={item.end}
                    // NavLink sets aria-current="page" itself when active — that, not the
                    // background colour, is what tells a screen reader "you are here".
                    className="nav-link"
                  >
                    {item.label}
                  </NavLink>
                </li>
              ))}
              <li>
                <NotificationsButton
                  unread={notifications.list?.unread ?? 0}
                  open={alertsOpen}
                  onToggle={toggleAlerts}
                  buttonRef={alertsButton}
                />
              </li>
            </ul>
          </div>
        </nav>

        {/* Inside the header, not after it, so the navigation and everything the strip
            says stick together as one block. What may appear here, and in what order, is
            decided in one place — see AppBanners. */}
        <AppBanners />

        {/* Under the strip, so a banner about a case sits above the row of open cases it
            might be about rather than between two of them. */}
        <OpenTabStrip state={openTabs} />

        <NotificationsPanel
          list={notifications.list}
          open={alertsOpen}
          onClose={closeAlerts}
          // Following a notification is a navigation, and the navigation moves focus to the
          // new screen itself — returning it to the button first would only make it jump twice.
          onFollow={() => setAlertsOpen(false)}
          onMarkRead={notifications.markRead}
        />
      </header>

      <div id="main-content" role="main" tabIndex={-1} ref={main} className="container">
        {needsSetup && !ALWAYS_OPEN.includes(pathname) ? (
          <Navigate to="/setup" replace />
        ) : (
          <OpenTabViews state={openTabs} render={(location) => <AppRoutes location={location} />} />
        )}
      </div>

      <footer className="footer" role="contentinfo">
        <div className="container">
          <p>
            אהבל המשפט — לקוח שולחני לנט המשפט.{" "}
            <NavLink to="/how-it-works">איך זה עובד</NavLink>
            {" · "}
            <NavLink to="/accessibility">הצהרת נגישות</NavLink>
          </p>
        </div>
      </footer>
    </>
  );
}

/**
 * Every screen, drawn at the location it is given.
 *
 * A location rather than the router's own, because the same table draws the main screen and
 * each open tab at once — the hidden ones at wherever they were left. See OpenTabViews.
 */
function AppRoutes({ location }: { location: Location | { pathname: string; search: string; hash: string } }) {
  return (
    <Routes location={location}>
      <Route path="/" element={<HomePage />} />
      <Route path="/setup" element={<FirstRunPage />} />
      {/* The dashboard and the case list are one screen now. */}
      <Route path="/cases" element={<Navigate to="/" replace />} />
      <Route path="/cases/:caseKey" element={<CaseDetailPage />} />
      {/* The per-case calendar became a tab inside the case, so the two hearing
          screens that used to explain each other are one. */}
      <Route path="/cases/:caseKey/calendar" element={<ToHearingsTab />} />
      <Route path="/cases/:caseKey/doc/:documentId" element={<DocumentPage />} />
      <Route
        path="/cases/:caseKey/doc/:documentId/attachment/:number"
        element={<AttachmentPage />}
      />
      {/* Documents from נט המשפט's own folder screens, which the API refuses. */}
      <Route path="/cases/:caseKey/portal-doc" element={<PortalDocumentPage />} />
      <Route path="/calendar" element={<CalendarPage />} />
      <Route path="/watched" element={<WatchedPage />} />
      {/* One watched case, at its own address — which is what a notification lands on. */}
      <Route path="/watched/:storageKey" element={<WatchedCasePage />} />
      {/* A published decision, shown here — the new-window link it replaces never opened. */}
      <Route path="/watched/:storageKey/decisions/:decisionId" element={<WatchedDocumentPage />} />
      {/* What changed in each version — the history behind the band shown after an update. */}
      <Route path="/versions" element={<VersionNotesPage />} />
      <Route path="/submit" element={<SubmitPage />} />
      <Route path="/settings" element={<SettingsPage />} />
      <Route path="/help" element={<HelpPage />} />
      <Route path="/how-it-works" element={<HowItWorksPage />} />
      <Route path="/accessibility" element={<AccessibilityPage />} />
    </Routes>
  );
}

/** Keeps old links to the per-case calendar working, now that it is a tab. */
function ToHearingsTab() {
  const { caseKey = "" } = useParams();
  return <Navigate to={`/cases/${encodeURIComponent(caseKey)}?tab=hearings`} replace />;
}
