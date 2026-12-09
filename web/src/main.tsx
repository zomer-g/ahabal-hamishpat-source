import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { HashRouter } from "react-router-dom";

import "./fonts.css";
import "./index.css";
import App from "./App";

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    {/* HashRouter, not BrowserRouter: the SPA is served from a loopback origin by
        Kestrel and must also open correctly from file:// during design review. */}
    <HashRouter>
      <App />
    </HashRouter>
  </StrictMode>,
);
