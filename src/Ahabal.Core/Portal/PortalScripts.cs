using System.Text.Json;

namespace Ahabal.Core.Portal;

/// <summary>
/// The scripts run inside the portal page.
///
/// They live here, as strings, rather than in the shell, because they are part of the
/// contract with נט המשפט — the same kind of knowledge as the SOAP operation table — and
/// because they need to be readable next to the code that consumes their output.
///
/// Two things shape all of them. The portal is ASP.NET WebForms rendering ag-Grid, so
/// there is no JSON endpoint to call and the data has to come out of the page. And the
/// page's own shape is not guaranteed: the browser extension that reads these same grids
/// carries fallbacks at every step and an explicit "page-shape-lost" state, because a
/// layout change upstream breaks extraction. Every script here reports what it found
/// rather than assuming, so a shape change surfaces as a clear signal instead of silently
/// producing nothing.
/// </summary>
public static class PortalScripts
{
    /// <summary>
    /// Collects the documents a script should search: the top one plus every same-origin
    /// frame, recursively.
    ///
    /// The portal is a WebForms shell that renders its working screens into a nested
    /// frame, so the grid holding the data is usually not in the top document. Searching
    /// only the top one finds the shell's own empty scaffolding grids and concludes the
    /// page never filled — which is exactly what a live run reported: the postback
    /// succeeded, the title was fine, and no row ever appeared.
    ///
    /// Cross-origin frames throw on access. They are skipped rather than allowed to abort
    /// the whole read, and the number of documents actually searched is reported, so a
    /// frame we could not reach is visible rather than silent.
    /// </summary>
    private const string Docs = """
        const allDocs = (root) => {
          const out = [];
          const walk = (w, depth) => {
            if (depth > 4) return;
            let d = null;
            try { d = w.document; } catch (e) { return; }   // cross-origin: not ours to read
            if (!d) return;
            out.push(d);
            for (let i = 0; i < w.frames.length; i++) {
              try { walk(w.frames[i], depth + 1); } catch (e) { /* skip */ }
            }
          };
          walk(root, 0);
          return out;
        };
        const docs = allDocs(window);
        const queryAll = (sel) => docs.flatMap((d) => [...d.querySelectorAll(sel)]);
        const allText = () => docs.map((d) => (d.body ? d.body.innerText : '')).join('\n');
        const docUrls = () => docs.map((d) => { try { return d.location.href; } catch (e) { return '?'; } });
        """;

    /// <summary>
    /// Reports the page's structure without interpreting it: grids, headers, row counts,
    /// postback targets, search fields, and which documents were searched. Run this first
    /// against any new page — extraction written against a page nobody has inspected is
    /// guesswork.
    /// </summary>
    public static string Describe => $$"""
        (() => {
          {{Docs}}
          const text = (el) => (el && el.textContent ? el.textContent.trim() : '');

          // ag-Grid renders headers and rows as divs with these roles, and the portal uses
          // it for every list. DevExtreme (dxDataGrid) appears on a few older screens.
          const agGrids = queryAll('.ag-root, [class*="ag-root"]').map((g, i) => ({
            index: i,
            id: g.id || null,
            headers: [...g.querySelectorAll('.ag-header-cell')].map((h) => text(h)).filter(Boolean),
            rowCount: g.querySelectorAll('.ag-row').length,
          }));

          const dxGrids = queryAll('.dx-datagrid').map((g, i) => ({
            index: i,
            id: g.id || null,
            headers: [...g.querySelectorAll('.dx-header-row td')].map((h) => text(h)).filter(Boolean),
            rowCount: g.querySelectorAll('.dx-data-row').length,
          }));

          const tables = queryAll('table')
            .filter((t) => t.rows.length > 1)
            .slice(0, 10)
            .map((t, i) => ({
              index: i,
              id: t.id || null,
              headers: [...t.rows[0].cells].map((c) => text(c)),
              rowCount: t.rows.length - 1,
            }));

          // __doPostBack targets are how anything is navigated here; without them we can
          // read a page but never move to the next one.
          const postbacks = queryAll('[href*="__doPostBack"], [onclick*="__doPostBack"]')
            .map((el) => {
              const src = (el.getAttribute('href') || '') + ' ' + (el.getAttribute('onclick') || '');
              const m = src.match(/__doPostBack\(['"]([^'"]+)['"]\s*(?:,\s*['"]([^'"]*)['"])?/);
              return m ? { target: m[1], argument: m[2] || '', label: text(el).slice(0, 60) } : null;
            })
            .filter(Boolean)
            .slice(0, 40);

          // Search fields and their submit buttons. Several portal screens render an empty
          // grid until criteria are supplied, so "no rows" can also mean "nothing asked
          // for yet" — a different problem with a different fix.
          const inputs = queryAll('input[type="text"], input[type="date"], select')
            .filter((el) => el.offsetParent !== null)
            .slice(0, 25)
            .map((el) => ({
              name: el.name || el.id || null,
              tag: el.tagName.toLowerCase(),
              value: (el.value || '').slice(0, 40),
            }));

          // Every clickable thing, whatever markup it uses and whether or not it is
          // currently laid out. A search button rendered as an <input type="image"> or a
          // <span onclick> is invisible to a query for buttons — and on these screens the
          // search button is the difference between an empty grid and the data.
          const controls = queryAll(
            'a, button, input[type="submit"], input[type="button"], input[type="image"],' +
            ' [onclick]')
            .slice(0, 80)
            .map((el) => ({
              tag: el.tagName.toLowerCase(),
              type: el.getAttribute('type') || null,
              name: el.name || el.id || null,
              label: (el.value || el.getAttribute('alt') || el.getAttribute('title') || text(el) || '').slice(0, 40),
              onclick: (el.getAttribute('onclick') || '').slice(0, 120),
              visible: el.offsetParent !== null,
            }))
            .filter((c) => c.name || c.label || c.onclick);

          // A consent gate the portal can raise over the page. Reported, never dismissed:
          // accepting terms on the lawyer's behalf is his to do, not this program's, and a
          // collector that clicks it once will click every future one unread.
          const consent = queryAll('[id*="TermsOfUse"], [id*="termsOfUse"]')
            .filter((el) => el.offsetParent !== null)
            .map((el) => el.id || el.name || el.tagName.toLowerCase());

          return JSON.stringify({
            url: location.href,
            title: document.title,
            consentGate: consent,
            hasViewState: queryAll('#__VIEWSTATE').length > 0,
            // How many documents were searched. 1 means no frame was reachable — either
            // there is none, or it is cross-origin and its contents are invisible to us.
            documents: docs.length,
            frameUrls: docUrls(),
            // The WAF answers a refusal with a normal-looking page; this is how we tell.
            blocked: /חסימת בקשה|Request Rejected/.test(allText()),
            agGrids,
            dxGrids,
            tables,
            postbacks,
            inputs,
            controls,
            bodyTextSample: allText().replace(/\s+/g, ' ').slice(0, 600),
          });
        })()
        """;

    /// <summary>
    /// Pulls every row out of an ag-Grid, keyed by column id.
    ///
    /// Reads the DOM rather than ag-Grid's internal model, because the portal's build
    /// exposes no stable API handle.
    ///
    /// Three details, each of which was getting the read wrong:
    ///
    /// **Only the centre container.** ag-Grid renders the same record into a pinned-left,
    /// a centre and a pinned-right container. Querying the whole grid returns each row two
    /// or three times, most copies with every cell blank — one hearing counted as three.
    ///
    /// **Keyed by col-id, not by header text.** The header cell's text arrives with the
    /// grid's own sort badge baked into it ("תאריך דיון 1"), so it is unstable as a key
    /// and ugly as a label. col-id is the application's own name for the column
    /// (CaseName, StartTime) and does not move. The Hebrew labels come back separately,
    /// for display.
    ///
    /// **The paging summary is the authority on completeness.** ag-Grid shows one page at
    /// a time, and without "1 עד 10 מתוך 25" there is no way to tell a complete list from
    /// the first page of a long one — so a partial read would be reported as the whole.
    /// </summary>
    public static string ReadGrid => $$"""
        ((gridIndex) => {
          {{Docs}}
          const grids = queryAll('.ag-root, [class*="ag-root"]');
          const grid = grids[gridIndex || 0];
          if (!grid) return JSON.stringify({ ok: false, error: 'grid-not-found', gridCount: grids.length });

          const text = (el) => (el && el.textContent ? el.textContent.replace(/\s+/g, ' ').trim() : '');

          const labels = {};
          [...grid.querySelectorAll('.ag-header-cell')].forEach((h) => {
            const id = h.getAttribute('col-id');
            if (id && !labels[id]) labels[id] = text(h);
          });

          // The centre container alone. See the note above on duplicated rows.
          const container = grid.querySelector('.ag-center-cols-container') || grid;

          const rows = [...container.querySelectorAll('.ag-row')].map((row) => {
            const record = {};

            // The row's place in the grid's model. ag-Grid draws only the rows in view, so
            // a long page is read by scrolling, and this is what joins the pieces without
            // dropping or doubling a row. A number, so it is never taken for a cell.
            const at = row.getAttribute('row-index');
            if (at !== null && at !== '' && !isNaN(+at)) record.__row_index = +at;

            [...row.querySelectorAll('.ag-cell')].forEach((cell, i) => {
              const key = cell.getAttribute('col-id') || ('col' + i);
              record[key] = text(cell);

              // A document or case link lives in the cell's postback, not in its text.
              const link = cell.querySelector('[onclick*="__doPostBack"], [href*="__doPostBack"]');
              if (link) {
                const src = (link.getAttribute('href') || '') + ' ' + (link.getAttribute('onclick') || '');
                const m = src.match(/__doPostBack\(['"]([^'"]+)['"]\s*,\s*['"]([^'"]*)['"]/);
                if (m) record['__postback_' + key] = { target: m[1], argument: m[2] };
              }
            });

            return record;
          }).filter((r) => Object.entries(r)
            .some(([k, v]) => !k.startsWith('__postback_') && typeof v === 'string' && v));

          // "1 עד 10 מתוך 25". Without it, a first page and a complete list are the same
          // thing to the reader.
          let paging = null;
          const panel = grid.querySelector('.ag-paging-row-summary-panel');
          if (panel) {
            const m = panel.textContent.trim().match(/(\d+)\s*עד\s*(\d+)\s*מתוך\s*(\d+)/);
            if (m) paging = { from: +m[1], to: +m[2], total: +m[3] };
          }

          // Whether rows are hidden below the fold. A page of 197 cases is drawn as the 17
          // that fit on screen, and the DOM holds nothing else. Whichever of the grid's own
          // viewports actually scrolls: 0.7.3 asked .ag-body-viewport alone, found it not
          // scrolling on the live case list, and never tried.
          const viewports = [...grid.querySelectorAll(
            '.ag-body-viewport, .ag-body-vertical-scroll-viewport, .ag-center-cols-viewport, .ag-body')];
          const viewport = viewports.find((v) => v.scrollHeight > v.clientHeight + 2) || viewports[0];
          const scroll = viewport
            ? { top: viewport.scrollTop, height: viewport.scrollHeight, client: viewport.clientHeight }
            : null;

          return JSON.stringify({
            ok: true,
            labels,
            headers: Object.values(labels),
            rowCount: rows.length,
            paging,
            scroll,
            rows,
          });
        })(GRID_INDEX)
        """;

    /// <summary>
    /// Brings a grid's undrawn rows into the DOM, by whichever means works on the page.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ag-Grid renders only the rows in view and those just beyond it. The case list shows a
    /// whole page of 197 cases as one long scroll, of which the DOM holds 17 at a time — so
    /// reading the DOM once returned 17 and the next button, correctly, said there was no next
    /// page.
    /// </para>
    /// <para>
    /// 0.7.3 had one way in — scroll <c>.ag-body-viewport</c> — and on the live list it found
    /// nothing to scroll and returned the 17 again, with nothing in the log to say why. So
    /// there are three ways now, tried in order by the reader, and a measurement:
    /// </para>
    /// <list type="bullet">
    /// <item><c>down</c> / <c>top</c>: scroll whichever of the grid's own viewports scrolls.</item>
    /// <item><c>grow:N</c> / <c>shrink</c>: make the grid's box tall enough for N rows, so
    /// ag-Grid draws them all at once, and put it back. It needs nothing to scroll, and the
    /// hidden window's size does not matter.</item>
    /// <item><c>keys</c>: focus the last drawn row and press the down arrow, as a person
    /// would. ag-Grid scrolls the focused row into view itself.</item>
    /// <item><c>measure</c>: sizes only — of the window, the grid and its viewports — for
    /// the log, when rows are still missing. No text from the page.</item>
    /// </list>
    /// <para>
    /// All of it is reading: none of it sends anything to the server, selects a row or
    /// clicks one.
    /// </para>
    /// </remarks>
    public static string ScrollGrid => $$"""
        ((scrollIndex, scrollStep) => {
          {{Docs}}
          const grids = queryAll('.ag-root, [class*="ag-root"]');
          const grid = grids[scrollIndex || 0];
          if (!grid) return JSON.stringify({ moved: false, reason: 'no-grid' });

          const parts = String(scrollStep).split(':');
          const mode = parts[0];
          const arg = +parts[1] || 0;
          const doc = grid.ownerDocument;
          const win = doc.defaultView || window;

          const drawn = () => [...(grid.querySelector('.ag-center-cols-container') || grid)
            .querySelectorAll('.ag-row')];
          const indexOf = (r) => { const a = r.getAttribute('row-index'); return a === null || a === '' ? -1 : +a; };
          const lastIndex = () => drawn().reduce((m, r) => Math.max(m, indexOf(r)), -1);
          const viewports = () => [...grid.querySelectorAll(
            '.ag-body-viewport, .ag-body-vertical-scroll-viewport, .ag-center-cols-viewport, .ag-body')];
          const scroller = () => viewports().find((v) => v.scrollHeight > v.clientHeight + 2);
          const rowHeight = () => { const r = drawn()[0]; return (r && r.offsetHeight) || 40; };
          const host = (grid.closest('.ag-root-wrapper') || grid).parentElement;
          const done = (moved, extra) => JSON.stringify(Object.assign({ moved, mode, last: lastIndex() }, extra || {}));

          if (mode === 'top') {
            let moved = false;
            for (const v of viewports()) if (v.scrollTop > 0) { v.scrollTop = 0; moved = true; }
            return done(moved);
          }

          if (mode === 'down') {
            const v = scroller();
            if (!v) return done(false, { reason: 'no-scroller' });
            const before = v.scrollTop;
            // Most of a screen, and never less than a few rows: a viewport only a few pixels
            // high would otherwise crawl.
            v.scrollTop = before + Math.max(Math.floor(v.clientHeight * 0.8), rowHeight() * 5);
            return done(v.scrollTop !== before, { top: v.scrollTop, height: v.scrollHeight, client: v.clientHeight });
          }

          if (mode === 'grow') {
            if (!host) return done(false, { reason: 'no-host' });
            if (host.dataset.ahabalHeight === undefined) host.dataset.ahabalHeight = host.style.height || '';
            host.style.height = Math.min(400000, Math.max(1, arg) * rowHeight() + 600) + 'px';
            return done(true, { height: host.style.height });
          }

          if (mode === 'shrink') {
            if (!host || host.dataset.ahabalHeight === undefined) return done(false);
            host.style.height = host.dataset.ahabalHeight;
            delete host.dataset.ahabalHeight;
            return done(true);
          }

          if (mode === 'keys') {
            const rows = drawn().filter((r) => indexOf(r) >= 0);
            if (!rows.length) return done(false, { reason: 'no-rows' });
            const last = rows.reduce((a, b) => (indexOf(b) > indexOf(a) ? b : a));
            const cell = last.querySelector('.ag-cell');
            if (!cell) return done(false, { reason: 'no-cell' });
            const before = indexOf(last);
            cell.focus();
            for (let k = 0; k < 10; k++) {
              (doc.activeElement || cell).dispatchEvent(new KeyboardEvent('keydown', {
                key: 'ArrowDown', code: 'ArrowDown', keyCode: 40, which: 40, bubbles: true, cancelable: true,
              }));
            }
            return done(lastIndex() > before, { before });
          }

          if (mode === 'measure') {
            const box = (v) => ({
              cls: String(v.className || v.tagName).replace(/\s+/g, ' ').slice(0, 80),
              top: v.scrollTop, height: v.scrollHeight, client: v.clientHeight,
            });
            const theme = grid.closest('[class*="ag-theme"]');
            return done(false, {
              window: { inner: win.innerHeight, width: win.innerWidth, hidden: doc.hidden },
              grid: Math.round(grid.getBoundingClientRect().height),
              host: host ? Math.round(host.getBoundingClientRect().height) : null,
              hostStyle: host ? host.style.height || '' : null,
              theme: theme ? String(theme.className).slice(0, 80) : null,
              drawn: drawn().length,
              rowHeight: rowHeight(),
              viewports: viewports().map(box),
            });
          }

          return done(false, { reason: 'unknown-mode' });
        })(GRID_INDEX, 'STEP')
        """;

    /// <summary>Substitutes the grid index and mode into <see cref="ScrollGrid"/>.</summary>
    public static string ScrollGridAt(int index, string step) =>
        ScrollGrid.Replace("GRID_INDEX", index.ToString()).Replace("'STEP'", "'" + step + "'");

    /// <summary>The two plain scrolls, which is what most callers want.</summary>
    public static string ScrollGridAt(int index, bool toTop) => ScrollGridAt(index, toTop ? "top" : "down");

    /// <summary>
    /// Moves the grid to its next page and reports whether it could.
    ///
    /// Paging, not scrolling: these grids show a fixed page and carry a "לדף הבא" button.
    /// Reading only what is on screen would quietly return the first ten of twenty-five.
    /// </summary>
    public static string NextPage => $$"""
        ((gridIndex) => {
          {{Docs}}
          const grids = queryAll('.ag-root, [class*="ag-root"]');
          const grid = grids[gridIndex || 0];
          if (!grid) return JSON.stringify({ clicked: false, reason: 'grid-not-found' });

          const first = () => {
            const c = grid.querySelector('.ag-center-cols-container');
            const r = c && c.querySelector('.ag-row');
            return r ? r.textContent.trim() : '';
          };

          // ag-Grid 33, which the portal runs, marks the button data-ref="btNext" and draws
          // it as a div with role=button. Asked only for ref="btNext" or a <button>, the
          // case list was "1 עד 17 מתוך 197" with no next button — so every sync read the
          // first page of twelve and called it the whole list.
          const label = (b) => ((b.textContent || '') + ' ' + (b.getAttribute('aria-label') || '')).trim();
          const button =
            grid.querySelector('[data-ref="btNext"], [ref="btNext"]') ||
            [...grid.querySelectorAll('button, a, [role="button"]')]
              .find((b) => /לדף הבא|הדף הבא|Next Page/.test(label(b)));

          if (!button) return JSON.stringify({ clicked: false, reason: 'no-next-button' });
          if (button.disabled || button.classList.contains('ag-disabled')
              || button.getAttribute('aria-disabled') === 'true') {
            return JSON.stringify({ clicked: false, reason: 'last-page' });
          }

          // The row we were on, so the caller can tell a page that turned from one that
          // did not — a next click that silently does nothing would otherwise loop.
          const before = first();
          button.click();
          return JSON.stringify({ clicked: true, before });
        })(GRID_INDEX)
        """;

    /// <summary>
    /// Finds the page methods this page itself calls.
    ///
    /// NGCS exposes ASP.NET page methods — Page.aspx/MethodName answering {"d": …} — and
    /// they are the JSON underneath the screens. Guessing their names is the wrong way
    /// round: the page's own scripts name them, and reading those is the difference
    /// between knowing an endpoint and hoping one exists.
    ///
    /// Reports what it finds without calling anything. Discovery and use are kept apart
    /// deliberately: this runs against a live court system, and a scan that also fired
    /// every endpoint it discovered would be issuing unreviewed requests.
    /// </summary>
    public static string FindEndpoints => $$"""
        (() => {
          {{Docs}}

          const found = new Map();
          const note = (url, where) => {
            if (!url) return;
            if (!found.has(url)) found.set(url, { url, seenIn: [] });
            const entry = found.get(url);
            if (entry.seenIn.length < 3 && !entry.seenIn.includes(where)) entry.seenIn.push(where);
          };

          // A page-method URL as it appears in the code that calls it: a path ending in
          // .aspx or .asmx followed by a method name.
          const pattern = /["'`]([^"'`]*\.(?:aspx|asmx)\/[A-Za-z_][A-Za-z0-9_]*)["'`]/g;

          const scan = (text, where) => {
            if (!text) return;
            let m;
            while ((m = pattern.exec(text)) !== null) note(m[1], where);
          };

          // Inline scripts only. External ones are listed below rather than fetched:
          // downloading them here would make this scan issue requests, which is exactly
          // what it must not do.
          docs.forEach((d, i) => {
            [...d.querySelectorAll('script:not([src])')].forEach((script, j) => {
              scan(script.textContent, `doc${i}/inline${j}`);
            });
          });

          // Inline handlers call page methods too, and they are not in any <script>.
          docs.forEach((d, i) => {
            [...d.querySelectorAll('[onclick], [href^="javascript:"]')].slice(0, 200)
              .forEach((el) => {
                scan((el.getAttribute('onclick') || '') + ' ' + (el.getAttribute('href') || ''),
                     `doc${i}/handler`);
              });
          });

          // Script files the page loaded, so a follow-up can look inside the likely ones.
          const scriptFiles = docs
            .flatMap((d) => [...d.querySelectorAll('script[src]')].map((s) => s.src))
            .filter((src, i, all) => all.indexOf(src) === i)
            .slice(0, 40);

          return JSON.stringify({
            endpoints: [...found.values()],
            scriptFiles,
            // Where a relative endpoint resolves from.
            base: location.origin + location.pathname.replace(/[^/]*$/, ''),
          });
        })()
        """;

    /// <summary>
    /// Issues one request from inside the page and returns what came back.
    ///
    /// From inside the page because that is the only place the session and the browser's
    /// own fingerprint exist together. The same request from an HttpClient carrying the
    /// same certificate was reset by the WAF; from here it is indistinguishable from the
    /// portal's own traffic, because it is the portal's own traffic.
    ///
    /// Returns a promise, so it must be run through EvaluateAsyncScript.
    /// </summary>
    /// <param name="maxChars">
    /// How much of the response body to bring back.
    ///
    /// The default is small on purpose: discovery probes only need enough to tell JSON from
    /// a login page from an error, and hauling whole documents across the script bridge to
    /// answer "does this endpoint exist" would be waste.
    ///
    /// Callers that want the payload have to say so. A page method that returns document
    /// images answers with hundreds of kilobytes of base64, and reading that through the
    /// probe's limit produced a body cut off mid-string — which failed to parse as JSON at
    /// exactly character 4000, reported as "expected end of string, but instead reached end
    /// of data". The truncation is now reported as itself rather than left to surface as a
    /// parse error about a document that arrived perfectly well.
    /// </param>
    public static string Fetch(string url, string method, string? jsonBody, int maxChars = 4000)
    {
        var urlLiteral = System.Text.Json.JsonSerializer.Serialize(url);
        var methodLiteral = System.Text.Json.JsonSerializer.Serialize(method);
        var bodyLiteral = jsonBody is null
            ? "null"
            : System.Text.Json.JsonSerializer.Serialize(jsonBody);

        return $$"""
            (async () => {
              const url = {{urlLiteral}};
              const method = {{methodLiteral}};
              const body = {{bodyLiteral}};

              try {
                const response = await fetch(url, {
                  method,
                  // The session cookie is the whole point of asking from in here.
                  credentials: 'same-origin',
                  headers: {
                    'Content-Type': 'application/json; charset=utf-8',
                    // ASP.NET page methods answer JSON only to a request that asks like
                    // the page does; without this they return the rendered page instead.
                    'X-Requested-With': 'XMLHttpRequest',
                  },
                  body: body === null ? undefined : body,
                });

                // Decoded from bytes, not with response.text().
                //
                // These page methods answer Hebrew as UTF-8 but do not always say so, and
                // where the charset is missing the fetch spec assumes UTF-8 anyway — which
                // is right for most of them and silently wrong for the ones still emitting
                // windows-1255. The result was a sitting whose type and judge came back as
                // replacement characters while its dates, being digits, looked perfect.
                //
                // So: try UTF-8 strictly, and fall back to windows-1255 when the bytes are
                // not valid UTF-8. Strict is the point — a lenient decode produces the
                // damaged text instead of reporting that it is damaged.
                const buffer = await response.arrayBuffer();

                let text;
                try {
                  text = new TextDecoder('utf-8', { fatal: true }).decode(buffer);
                } catch (e) {
                  text = new TextDecoder('windows-1255').decode(buffer);
                }

                return {
                  status: response.status,
                  contentType: response.headers.get('content-type'),
                  length: text.length,
                  body: text.slice(0, {{maxChars}}),
                  truncated: text.length > {{maxChars}},
                };
              } catch (e) {
                return { status: 0, error: String(e) };
              }
            })()
            """;
    }

    /// <summary>Substitutes the grid index into <see cref="NextPage"/>.</summary>
    public static string NextPageAt(int index) => NextPage.Replace("GRID_INDEX", index.ToString());


    /// <summary>
    /// Finds the control that runs this screen's search, by its visible label.
    ///
    /// Several portal screens render their grid empty until a search is submitted, so
    /// reaching the screen is not the same as having the data. The button is not always a
    /// __doPostBack anchor — on the case list it is a plain submit input — so it has to be
    /// found by what it says rather than by how it posts.
    ///
    /// The labels are a closed allow-list, deliberately. This runs unattended against a
    /// live court system, and "click whatever looks like the primary button" is how an
    /// automation ends up pressing מחיקה or הגשה. Anything not on the list is not clicked,
    /// even if that means collecting nothing.
    /// </summary>
    public static string FindSearchButton => $$"""
        (() => {
          {{Docs}}
          const text = (el) => (el && el.textContent ? el.textContent.trim() : '');
          const allowed = ['הצגת דו"ח', 'הצגת דוח', 'הצג', 'חפש', 'חיפוש', 'הפעל', 'בצע'];

          const candidates = queryAll(
            'a, button, input[type="submit"], input[type="button"], input[type="image"]')
            .filter((el) => el.offsetParent !== null)
            .map((el) => ({
              el,
              name: el.name || el.id || null,
              label: (el.value || el.getAttribute('alt') || el.getAttribute('title') || text(el) || '').trim(),
            }))
            // "נקה" clears the form and would silently undo a search; it must never match
            // by being a near-neighbour of an allowed word.
            .filter((c) => c.label && allowed.some((a) => c.label === a || c.label.startsWith(a)));

          const hit = candidates[0];
          return JSON.stringify({
            found: !!hit,
            name: hit ? hit.name : null,
            label: hit ? hit.label : null,
            considered: candidates.length,
          });
        })()
        """;

    /// <summary>Substitutes the grid index into <see cref="ReadGrid"/>.</summary>
    public static string ReadGridAt(int index) => ReadGrid.Replace("GRID_INDEX", index.ToString());

    /// <summary>
    /// Returns the raw value of a folder screen's hidden data store.
    /// </summary>
    /// <remarks>
    /// The pleas and motions screens render their grids from a JSON array kept in a hidden
    /// input — <c>PleaDocumentsGridArrayStore</c>, <c>MotionsAndInstructionsGridArrayStore</c>.
    /// Every row is in it, not only the page on screen, and each carries <c>Attch</c>: the
    /// attachments the "+" of a row unfolds, which are never in the grid's own cells. Read,
    /// never written, and returned as text so the parsing happens in C# under a test.
    /// </remarks>
    public static string ReadArrayStore(string inputId) => $$"""
        (() => {
          {{Docs}}
          const id = {{JsonSerializer.Serialize(inputId)}};
          for (const d of docs) {
            const input = d.getElementById(id);
            if (input) return JSON.stringify({ found: true, value: input.value || '' });
          }
          return JSON.stringify({ found: false, value: null });
        })()
        """;

    /// <summary>
    /// Reports whether the page — every reachable document of it — mentions any of the
    /// given strings, and where the browser currently is.
    /// </summary>
    /// <remarks>
    /// The whole text, not a sample. <see cref="Describe"/> carries 600 characters of body
    /// text, which the upper menu alone can fill, and the case banner on a folder screen
    /// is an ag-Grid rendered after the page loads — so a check against the sample, taken
    /// the instant navigation completed, could not see a case number that was about to be
    /// drawn. Whitespace is stripped from both sides before comparing: the banner can
    /// break a number across elements.
    /// </remarks>
    public static string ContainsText(IEnumerable<string> needles)
    {
        var literal = System.Text.Json.JsonSerializer.Serialize(
            needles.Select(n => n.Replace(" ", string.Empty)).ToArray());

        return $$"""
            (() => {
              {{Docs}}
              const needles = {{literal}};
              const text = allText().replace(/\s+/g, '');
              const found = needles.filter((n) => n && text.includes(n));
              return JSON.stringify({
                found: found.length > 0,
                matched: found,
                url: location.href,
                title: document.title,
                length: text.length,
              });
            })()
            """;
    }

    /// <summary>
    /// Why a case did not open: what the page says, and what its own row offers.
    /// </summary>
    /// <remarks>
    /// Run only after a click that left the browser on the case list. Until now that
    /// situation produced one sentence — "the click did not open it" — which describes our
    /// side of the exchange and says nothing about the court's. נט המשפט answered; nobody
    /// read the answer.
    ///
    /// Two things come back, because there are two candidate explanations and they need
    /// different fixes. <c>messages</c> is whatever the page is showing that reads like a
    /// message: ASP.NET validation summaries, the label controls WebForms screens put
    /// errors in, and anything marked as an alert. If נט המשפט refused in words, this is
    /// where the words are. <c>anchors</c> is how many controls on the page carry exactly
    /// this postback and whether the one we clicked was visible and enabled — because a
    /// grid renders the same row into several containers, and clicking a copy that is
    /// hidden would look identical from the outside.
    ///
    /// Nothing here is interpreted. The portal's own text is returned verbatim, and the
    /// caller decides what to do with it.
    /// </remarks>
    public static string WhyNotOpened(string target, string argument)
    {
        var targetLiteral = System.Text.Json.JsonSerializer.Serialize(target);
        var argumentLiteral = System.Text.Json.JsonSerializer.Serialize(argument);

        return $$"""
            (() => {
              {{Docs}}
              const target = {{targetLiteral}};
              const argument = {{argumentLiteral}};

              const visible = (e) => {
                try {
                  const r = e.getBoundingClientRect();
                  const s = (e.ownerDocument.defaultView || window).getComputedStyle(e);
                  return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none';
                } catch (err) { return false; }
              };

              // Where a WebForms screen puts something it wants to say. Matched on the
              // shapes ASP.NET actually renders rather than on any one id, because no id
              // here has been catalogued and guessing one finds nothing.
              const selector = [
                '[role="alert"]',
                '.ValidationSummary', '[id*="ValidationSummary"]',
                '[id*="lblError"]', '[id*="lblMessage"]', '[id*="lblMsg"]',
                '[id*="Error"][id*="Label"]', '[class*="error"]', '[class*="Error"]',
                '[class*="message"]', '[class*="Message"]',
              ].join(',');

              const messages = [...new Set(
                queryAll(selector)
                  .filter(visible)
                  .map((e) => (e.innerText || '').replace(/\s+/g, ' ').trim())
                  // A container matched by class can be the whole page. Bounded on both
                  // ends: too short is a stray label, too long is not a message.
                  .filter((s) => s.length > 1 && s.length < 400))];

              const parse = (e) => {
                const src = (e.getAttribute('href') || '') + ' ' + (e.getAttribute('onclick') || '');
                const m = src.match(/__doPostBack\(\s*['"]([^'"]+)['"]\s*(?:,\s*['"]([^'"]*)['"])?\s*\)/);
                return m ? { target: m[1], argument: m[2] || '' } : null;
              };

              const matching = queryAll('[href*="__doPostBack"], [onclick*="__doPostBack"]')
                .filter((e) => { const p = parse(e); return p && p.target === target && p.argument === argument; });

              return JSON.stringify({
                url: location.href,
                title: document.title,
                messages,
                anchors: matching.length,
                // The one that would be clicked is the first in document order, which is
                // what the postback script picks.
                firstVisible: matching.length > 0 ? visible(matching[0]) : null,
                anyVisible: matching.some(visible),
                documents: docs.length,
              });
            })()
            """;
    }

    /// <summary>
    /// Finds the "choose your standing in this case" modal: <c>choiceBox</c> holds the
    /// capacities, <c>box</c> holds the capacities and the buttons.
    /// </summary>
    /// <remarks>
    /// Shared by the two scripts below so that reading the dialog and answering it are
    /// certain to be looking at the same element. Located by its own words rather than by an
    /// id nobody has catalogued: the smallest visible element carrying the prompt is the
    /// dialog's own text, and any larger ancestor is the page around it.
    ///
    /// Two boxes rather than one, from a live run. Climbing until the first ancestor with
    /// *any* control stopped at the table holding the radios — and the modal keeps ביטול and
    /// אישור in a footer beside that table, not inside it. The options were read correctly
    /// and there was no way to submit them, so the case still did not open and the report
    /// read "לא נמצא כפתור אישור. הכפתורים שהוצעו: " with nothing after it. The climb now
    /// continues until one ancestor holds both, and stops at the nearest such — the further
    /// up it goes the more of the page it takes in, and a stray אישור elsewhere on the
    /// screen is not this dialog's.
    ///
    /// Matched on "בחר את מעמדך" with the spacing left loose, because the portal renders the
    /// prompt across elements and a normalised text node is all that survives.
    /// </remarks>
    private const string StandingBox = """
        const visible = (e) => {
          try {
            const r = e.getBoundingClientRect();
            const s = (e.ownerDocument.defaultView || window).getComputedStyle(e);
            return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none';
          } catch (err) { return false; }
        };
        const clean = (s) => (s || '').replace(/\s+/g, ' ').trim();
        const asks = (e) =>
          /בחר\s*את\s*מעמדך/.test(clean(e.textContent));

        const pressable = (e) =>
          [...e.querySelectorAll('input[type="submit"], input[type="button"], button, a')]
            .filter(visible)
            .map((b) => ({ el: b, label: clean(b.value || b.textContent) }))
            .filter((b) => b.label.length > 0);

        // The words this dialog answers with. Used to recognise its footer, and — in
        // ChooseStanding — to decide what may be clicked at all.
        const answers = ['אישור', 'אשר', 'המשך', 'ביטול'];

        const prompts = queryAll('*').filter((e) =>
          visible(e) && asks(e) && ![...e.children].some(asks));

        let choiceBox = null;
        let box = null;
        let climbed = -1;

        if (prompts.length > 0) {
          choiceBox = prompts[0];
          for (let i = 0; i < 6 && choiceBox.parentElement; i++) {
            if (choiceBox.querySelector('input[type="radio"], select')) break;
            choiceBox = choiceBox.parentElement;
          }

          const answerable = (e) => pressable(e).some((b) => answers.includes(b.label));

          box = choiceBox;
          climbed = 0;
          while (climbed < 8 && box.parentElement && !answerable(box)) {
            box = box.parentElement;
            climbed++;
          }

          // Never found one. Reported as such rather than left looking like a box that
          // simply has no buttons in it.
          if (!answerable(box)) { box = choiceBox; climbed = -1; }
        }
        """;

    /// <summary>
    /// The "choose your standing in this case" dialog, if נט המשפט is showing one.
    /// </summary>
    /// <remarks>
    /// Some cases list the same card-holder in more than one capacity — an association and
    /// the private person behind it — and the portal will not open such a case until it is
    /// told which. It asks in a modal, and until this existed nobody answered: the click on
    /// the row appeared to do nothing, the browser stayed on the list, and three cases in a
    /// live practice were permanently unreadable for what looked like a refusal.
    ///
    /// The dialog's own warning is why this reads rather than guesses:
    /// "בחירה זו עשויה להשפיע/לשנות את זהותך באתר". Picking the wrong option does not fail —
    /// it opens the case as somebody else and changes who the session is, so everything
    /// collected afterwards is filed under the wrong capacity. The options come back
    /// labelled, and the caller matches them against the identity the case is tracked under.
    ///
    /// Each button comes back with the address it posts to as well as its label, so the
    /// confirm can be fired by <see cref="IPortalBrowser.PostBackAsync"/> — which waits for
    /// the navigation — rather than clicked from script that then has nothing to wait on.
    /// </remarks>
    public static string ReadStandingDialog => $$"""
        (() => {
          {{Docs}}
          {{StandingBox}}
          if (!box) return JSON.stringify({ found: false });

          const labelFor = (input) => {
            const doc = input.ownerDocument;
            if (input.id) {
              const l = doc.querySelector('label[for="' + input.id + '"]');
              if (l) return clean(l.textContent);
            }
            const wrap = input.closest('label');
            if (wrap) return clean(wrap.textContent);
            const row = input.closest('tr, li, div');
            return row ? clean(row.textContent) : '';
          };

          // How a control addresses the server: the postback it carries if it is an anchor,
          // otherwise its own name — which is what ASP.NET posts for a submit input, and
          // what PostBackAsync resolves back to the element.
          const address = (e) => {
            const src = (e.getAttribute('href') || '') + ' ' + (e.getAttribute('onclick') || '');
            const m = src.match(/__doPostBack\(\s*['"]([^'"]+)['"]\s*(?:,\s*['"]([^'"]*)['"])?\s*\)/);
            if (m) return { target: m[1], argument: m[2] || '' };
            const name = e.name || e.id || '';
            return name ? { target: name.split(':').join('$'), argument: '' } : null;
          };

          // The capacities come from the box that holds them, and only that one. A wider
          // element would take in the radios of whatever else is on the screen.
          const radios = [...choiceBox.querySelectorAll('input[type="radio"]')]
            .filter(visible)
            .map((e, i) => ({
              kind: 'radio',
              index: i,
              value: e.value || '',
              label: labelFor(e),
              // Reported rather than acted on. A radio that posts back on its own would
              // navigate the moment it is set, and the log is where that shows up.
              posts: /__doPostBack/.test(e.getAttribute('onclick') || ''),
            }));

          const selects = [...choiceBox.querySelectorAll('select')].filter(visible);
          const options = selects.length > 0
            ? [...selects[0].options].map((o, i) => ({
                kind: 'option',
                index: i,
                value: o.value || '',
                label: clean(o.textContent),
                posts: /__doPostBack/.test(selects[0].getAttribute('onchange') || ''),
              }))
            : [];

          const buttons = pressable(box).map(({ el, label }) => {
            const a = address(el);
            return { label, target: a ? a.target : null, argument: a ? a.argument : '' };
          });

          return JSON.stringify({
            found: true,
            prompt: clean(prompts[0].textContent).slice(0, 300),
            choices: radios.length > 0 ? radios : options,
            buttons,
            // How far above the choices the buttons were found, and -1 when they were not.
            // A dialog we cannot submit is reported with every clickable label on the page
            // beside it: the first live run came back with an empty button list and nothing
            // to say why, which cost a whole round.
            climbed,
            elsewhere: climbed >= 0
              ? []
              : queryAll('input[type="submit"], input[type="button"], button, a')
                  .filter(visible)
                  .map((e) => clean(e.value || e.textContent))
                  .filter((s) => s.length > 0)
                  .slice(0, 24),
          });
        })()
        """;

    /// <summary>
    /// Marks one option in the standing dialog, without submitting it.
    /// </summary>
    /// <remarks>
    /// By index rather than by text, because the caller has already matched the label
    /// against the identity it wants; re-matching here would be a second chance to choose
    /// differently, and the two could disagree.
    ///
    /// Marking and confirming are separate steps for the same reason they are separate in
    /// <see cref="SelectIdentity"/>: the confirm is a postback, and a postback replaces the
    /// document. It is fired by <see cref="IPortalBrowser.PostBackAsync"/>, which waits for
    /// the navigation the way every other portal action does. A radio is set rather than
    /// clicked so that a control carrying its own postback cannot navigate out from under
    /// the caller before the choice is confirmed.
    /// </remarks>
    public static string ChooseStanding(string kind, int index)
    {
        var kindLiteral = System.Text.Json.JsonSerializer.Serialize(kind);

        return $$"""
            (() => {
              {{Docs}}
              {{StandingBox}}
              if (!box) return JSON.stringify({ ok: false, why: 'no-dialog' });

              const kind = {{kindLiteral}};
              const wanted = {{index}};

              // choiceBox, not box: the same element the options were counted in, or the
              // index the caller matched would point at a different control than the one it
              // read — the two must not be able to disagree.
              if (kind === 'radio') {
                const radios = [...choiceBox.querySelectorAll('input[type="radio"]')].filter(visible);
                if (!radios[wanted]) return JSON.stringify({ ok: false, why: 'no-such-choice' });
                radios[wanted].checked = true;
                radios[wanted].dispatchEvent(new Event('input', { bubbles: true }));
                radios[wanted].dispatchEvent(new Event('change', { bubbles: true }));
                return JSON.stringify({ ok: true, chosen: radios[wanted].value || '' });
              }

              const select = [...choiceBox.querySelectorAll('select')].filter(visible)[0];
              if (!select || !select.options[wanted]) {
                return JSON.stringify({ ok: false, why: 'no-such-choice' });
              }

              select.selectedIndex = wanted;
              select.dispatchEvent(new Event('input', { bubbles: true }));
              select.dispatchEvent(new Event('change', { bubbles: true }));
              return JSON.stringify({ ok: true, chosen: select.options[wanted].value || '' });
            })()
            """;
    }

    /// <summary>
    /// Every grid on the page with its headers and its row count, in one call.
    /// </summary>
    /// <remarks>
    /// <see cref="CountRows"/> totals every grid together, which is wrong on a folder
    /// screen: the case banner is itself a populated grid and sits first, so the total is
    /// non-zero from the moment the page loads and a wait on it returns immediately —
    /// before the screen's own list has drawn a single row. Reported per grid, the caller
    /// can wait for the grid it actually wants.
    /// </remarks>
    public static string GridSummary => $$"""
        (() => {
          {{Docs}}
          const text = (el) => (el && el.textContent ? el.textContent.replace(/\s+/g, ' ').trim() : '');
          const grids = queryAll('.ag-root, [class*="ag-root"]');

          return JSON.stringify({
            url: location.href,
            title: document.title,
            documents: docs.length,
            // "No records" is a real answer and must not be waited out to a timeout.
            empty: /לא נמצאו|אין נתונים|No Rows|no records/i.test(allText()),
            grids: grids.map((g, i) => {
              // The centre container alone: ag-Grid repeats each record into pinned-left,
              // centre and pinned-right, and the copies are mostly blank.
              const container = g.querySelector('.ag-center-cols-container') || g;
              return {
                index: i,
                headers: [...g.querySelectorAll('.ag-header-cell')].map(text).filter(Boolean),
                rows: [...container.querySelectorAll('.ag-row')]
                  .filter((r) => r.textContent && r.textContent.trim()).length,
              };
            }),
          });
        })()
        """;

    /// <summary>
    /// Reads the identity picker נט המשפט puts in its own header.
    /// </summary>
    /// <remarks>
    /// One card can carry several identities in נט המשפט — the lawyer, an association they
    /// represent, and the private person behind both — and which one is selected decides
    /// which cases the portal will show. The portal exposes this as a plain select in the
    /// header of every page:
    ///
    ///   &lt;select name="Header1:ddlUserIdentityType" onchange="__doPostBack(...)"&gt;
    ///     &lt;option selected value="1"&gt;עו"ד פלוני מ.ר. 12345&lt;/option&gt; …
    ///
    /// The control's name prefix moves with the page — Header1, header, _ctl0:Header — so
    /// the postback target is read off the element rather than written down here. It is the
    /// element's own name with the colons turned into the dollars ASP.NET posts back with.
    /// </remarks>
    public static string ReadIdentities => $$"""
        (() => {
          {{Docs}}
          const select = queryAll('select').find((s) =>
            (s.name || '').indexOf('ddlUserIdentityType') > -1 ||
            (s.id || '').indexOf('ddlUserIdentityType') > -1);

          if (!select) return JSON.stringify({ found: false, identities: [] });

          const name = select.name || select.id || '';

          return JSON.stringify({
            found: true,
            // ASP.NET renders a control's UniqueID with colons here and expects dollars
            // in __EVENTTARGET.
            target: name.split(':').join('$'),
            selected: select.value,
            identities: [...select.options].map((o) => ({
              value: o.value,
              label: (o.textContent || '').replace(/\s+/g, ' ').trim(),
              selected: o.selected,
            })),
          });
        })()
        """;

    /// <summary>
    /// Sets the identity picker to one option, without submitting it.
    /// </summary>
    /// <remarks>
    /// Setting the value and firing the postback are separate steps on purpose. The
    /// select's own onchange calls __doPostBack after a timeout, and racing it produced a
    /// postback carrying the previous value — so the value is written here and the postback
    /// is fired by <see cref="IPortalBrowser.PostBackAsync"/>, which waits for the
    /// navigation the way every other portal action does.
    /// </remarks>
    public static string SelectIdentity(string value)
    {
        var literal = System.Text.Json.JsonSerializer.Serialize(value);

        return $$"""
            (() => {
              {{Docs}}
              const wanted = {{literal}};
              const select = queryAll('select').find((s) =>
                (s.name || '').indexOf('ddlUserIdentityType') > -1 ||
                (s.id || '').indexOf('ddlUserIdentityType') > -1);

              if (!select) return JSON.stringify({ ok: false, reason: 'no-select' });

              const option = [...select.options].find((o) => o.value === wanted);
              if (!option) {
                return JSON.stringify({
                  ok: false, reason: 'no-option',
                  available: [...select.options].map((o) => o.value),
                });
              }

              select.value = wanted;
              return JSON.stringify({ ok: true, label: (option.textContent || '').trim() });
            })()
            """;
    }

    /// <summary>
    /// Writes the opening-date range of "התיקים שלי" into its search form, without submitting it.
    /// </summary>
    /// <remarks>
    /// The form opens with a range of one year back from today, and a search submitted as it is
    /// lists only the cases opened in that year. On 13.9 that was 6 cases under an identity that
    /// has dozens, and a case opened a few days before the year began could not be found at all.
    ///
    /// Values only, no events: a change handler on either field could post the form back before
    /// the search does, and the search would then run against a page that has forgotten them.
    /// ASP.NET reads what the fields hold when the form is posted, which is all this needs.
    /// </remarks>
    public static string SetCaseListDateRange(DateOnly from, DateOnly to)
    {
        var fromLiteral = System.Text.Json.JsonSerializer.Serialize(
            from.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture));
        var toLiteral = System.Text.Json.JsonSerializer.Serialize(
            to.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture));

        return $$"""
            (() => {
              {{Docs}}
              const find = (key) => queryAll('input').find((i) =>
                (i.name || '').indexOf(key) > -1 || (i.id || '').indexOf(key) > -1);
              const from = find('fromDateCalendar');
              const to = find('toDateCalendar');

              if (!from || !to) return JSON.stringify({ ok: false, reason: 'no-fields' });

              const before = (from.value || '') + '–' + (to.value || '');
              from.value = {{fromLiteral}};
              to.value = {{toLiteral}};

              return JSON.stringify({
                ok: from.value === {{fromLiteral}} && to.value === {{toLiteral}},
                reason: 'not-kept',
                before,
              });
            })()
            """;
    }

    /// <summary>
    /// Finds the viewer's document number, wherever the viewer ended up.
    /// </summary>
    /// <remarks>
    /// Opening a document is a postback that asks for a new window. Headless, that window
    /// is brought into this one, so the viewer usually becomes the current page — but it
    /// can also land in a frame. The document number is a 32-character hex id that appears
    /// only in the viewer's own URL: it is not in the row, not in the markup, and not
    /// derivable from the case. Without it there is nothing to ask the image endpoints for.
    ///
    /// It also reports any <c>MessageLS_*</c> dialog that is showing, because the site can
    /// answer a document click with one instead of the viewer — the public site says
    /// "מסמך אינו זמין כעת." that way — and a probe that only looks for the viewer turns that
    /// answer into "no document id was found". The words are taken without the dialog's own
    /// button, so the refusal can be repeated as the site put it.
    /// </remarks>
    public static string FindViewerDocument => $$"""
        (() => {
          {{Docs}}
          const urls = docUrls();
          let documentNumber = null;
          for (const url of urls) {
            const match = /DocumentNumber=([0-9a-fA-F]{32})/.exec(url || '');
            if (match) { documentNumber = match[1]; break; }
          }

          const shown = (el) => {
            for (let e = el; e && e.nodeType === 1; e = e.parentElement) {
              const style = e.ownerDocument.defaultView.getComputedStyle(e);
              if (style.display === 'none' || style.visibility === 'hidden') return false;
            }
            return true;
          };

          const messages = [];
          for (const el of queryAll('[id^="MessageLS_"]')) {
            if (!shown(el)) continue;
            const copy = el.cloneNode(true);
            copy.querySelectorAll('a, button, input').forEach((b) => b.remove());
            const text = (copy.textContent || '').replace(/\s+/g, ' ').trim();
            // The dialog and its container carry the same words under two ids.
            if (text && !messages.some((m) => m.text === text)) messages.push({ id: el.id, text });
          }

          return JSON.stringify({ documentNumber, urls, title: document.title, messages });
        })()
        """;

    /// <summary>
    /// Finds a postback link by the text it shows, from a closed list of labels.
    /// </summary>
    /// <remarks>
    /// The portal's folder screens are not reachable by URL. Asking for
    /// PleaDocumentsList.aspx directly returns a redirect to the case's details page, which
    /// answers 200 and looks like a page that simply had no pleas on it — the failure this
    /// layer exists to prevent. They are opened from the case's own folder tree, whose
    /// links are __doPostBack anchors with no stable id, so the visible name is the only
    /// handle there is.
    ///
    /// The labels are a closed allow-list and are tried in the order given, most specific
    /// first. This runs unattended against a live court system: "click the link that looks
    /// right" is how an automation ends up pressing הגשה. Every candidate found is reported
    /// alongside, so a failure names what the page did offer rather than only what it did
    /// not.
    /// </remarks>
    public static string FindPostback(IEnumerable<string> labels)
    {
        var literal = System.Text.Json.JsonSerializer.Serialize(labels.ToArray());

        return $$"""
            (() => {
              {{Docs}}
              const allowed = {{literal}};
              const text = (el) => (el && el.textContent ? el.textContent.replace(/\s+/g, ' ').trim() : '');

              const parse = (el) => {
                const src = (el.getAttribute('href') || '') + ' ' + (el.getAttribute('onclick') || '');
                const m = src.match(/__doPostBack\(\s*['"]([^'"]+)['"]\s*(?:,\s*['"]([^'"]*)['"])?\s*\)/);
                return m ? { target: m[1], argument: m[2] || '' } : null;
              };

              const candidates = queryAll('[href*="__doPostBack"], [onclick*="__doPostBack"]')
                .map((el) => ({ label: text(el), postback: parse(el) }))
                .filter((c) => c.label && c.postback);

              // In the order the caller gave them: the first label is the exact name of the
              // screen, the ones after it are fallbacks.
              let hit = null;
              for (const wanted of allowed) {
                hit = candidates.find((c) => c.label === wanted) ||
                      candidates.find((c) => c.label.startsWith(wanted));
                if (hit) break;
              }

              return JSON.stringify({
                found: !!hit,
                label: hit ? hit.label : null,
                target: hit ? hit.postback.target : null,
                argument: hit ? hit.postback.argument : null,
                // What the page did offer. A failure that names only what was missing
                // cannot be acted on; this is what makes the next attempt informed.
                candidates: candidates.slice(0, 60).map((c) => c.label + ' → ' + c.postback.target),
              });
            })()
            """;
    }

    /// <summary>
    /// Reports how many grid rows are currently rendered, across every grid in every
    /// document we can reach.
    ///
    /// The portal renders its grids empty and fills them afterwards — the personal area
    /// page came back with 27 grids and not one row, because it was read the instant the
    /// navigation completed. Reading at that moment yields a perfectly structured, wholly
    /// empty result, which is the worst possible failure here: it looks like a lawyer with
    /// no cases rather than a page that had not finished loading.
    /// </summary>
    public static string CountRows => $$"""
        (() => {
          {{Docs}}
          const grids = queryAll('.ag-root, [class*="ag-root"]');
          // Only rows carrying text. ag-Grid's duplicated and spacer rows would otherwise
          // make an empty grid look populated, and the wait would stop too early.
          const rows = grids.reduce((n, g) => n + [...g.querySelectorAll('.ag-row')]
            .filter((r) => r.textContent && r.textContent.trim()).length, 0);
          // "No records" is a real answer and must not be waited out to a timeout.
          const empty = /לא נמצאו|אין נתונים|No Rows|no records/i.test(allText());
          return JSON.stringify({ grids: grids.length, rows, empty, documents: docs.length });
        })()
        """;
}
