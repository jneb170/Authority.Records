// The e2e tests' `test` and `expect`: Playwright's, plus a fixture that makes a failed test explain itself in the
// job log. CI keeps the HTML report only as an artifact, which most readers cannot open, so on a failure this prints
// to stdout (the list reporter writes it into the log) what the page looked like when the test gave up: the
// comboboxes and their lists, the focus, the scroll position and every scroll since the page loaded, the last API
// calls with their answers, and the main region's accessibility tree. It only reads; it never changes what a test
// does or asserts. Every spec imports `test` and `expect` from here, not from '@playwright/test'.
import { test as base, type Page, type Response } from '@playwright/test';

export { expect } from '@playwright/test';

/** How many API calls the report keeps, newest last. */
const keptCalls = 15;
/** How much of an answer's body is printed. */
const bodyChars = 400;
/** How much of the accessibility tree is printed. */
const treeChars = 4000;

interface ApiCall {
  at: number;
  method: string;
  path: string;
  status?: number;
  ms?: number;
  response?: Response;
}

/** Records every scroll (any element, captured) with its time, before the page's own scripts run. */
function recordScrolls() {
  const w = window as unknown as { __e2eScrolls?: string[] };
  w.__e2eScrolls = [];
  addEventListener(
    'scroll',
    (e) => {
      const t = e.target as Element | Document;
      const name = t instanceof Document ? 'document' : `${t.nodeName}${t.id ? `#${t.id}` : ''}`;
      w.__e2eScrolls?.push(`${Math.round(performance.now())}ms ${name} y=${Math.round(window.scrollY)}`);
    },
    { capture: true, passive: true },
  );
}

/** The page's state as JSON: every combobox and its list, the focus, the scroll position and the scrolls. */
function readState() {
  const text = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim().slice(0, 120);
  const labelOf = (el: Element) => {
    const by = el.getAttribute('aria-labelledby');
    if (by)
      return by
        .split(/\s+/)
        .map((id) => text(document.getElementById(id)))
        .join(' ');
    return el.getAttribute('aria-label') ?? text((el as HTMLInputElement).labels?.[0] ?? null);
  };
  const comboboxes = Array.from(document.querySelectorAll('[role="combobox"]')).map((box) => {
    const listId = box.getAttribute('aria-controls');
    const list = listId ? document.getElementById(listId) : null;
    return {
      label: labelOf(box),
      value: (box as HTMLInputElement).value,
      expanded: box.getAttribute('aria-expanded'),
      focused: document.activeElement === box,
      list: list ? Array.from(list.querySelectorAll('[role="option"]')).map(text) : null,
    };
  });
  const active = document.activeElement;
  return JSON.stringify(
    {
      url: location.pathname + location.search,
      now: `${Math.round(performance.now())}ms`,
      scrollY: Math.round(window.scrollY),
      focus:
        !active || active === document.body
          ? 'BODY'
          : `${active.nodeName}${active.getAttribute('role') ? ` role=${active.getAttribute('role')}` : ''} "${
              active.getAttribute('aria-label') ?? text(active)
            }"`,
      comboboxes,
      listboxes: Array.from(document.querySelectorAll('[role="listbox"]')).map((l) => ({
        id: l.id,
        options: Array.from(l.querySelectorAll('[role="option"]')).map(text),
      })),
      scrolls: (window as unknown as { __e2eScrolls?: string[] }).__e2eScrolls ?? [],
    },
    null,
    1,
  );
}

/** One page's state and accessibility tree, and the API calls when they were recorded on it. */
async function report(page: Page, calls: ApiCall[] | undefined, started: number): Promise<string> {
  const lines: string[] = [];
  lines.push(`page ${page.url()}`);
  lines.push(`state ${await page.evaluate(readState).catch((e: unknown) => `not read: ${String(e)}`)}`);
  if (calls) lines.push(`last ${calls.length} API calls (ms from the test's start; "pending" never answered):`);
  for (const c of calls ?? []) {
    let body = '';
    if (c.response) {
      body = await c.response
        .text()
        .then((t) => t.replace(/\s+/g, ' ').slice(0, bodyChars))
        .catch(() => '(body gone)');
    }
    lines.push(
      `  +${c.at - started}ms ${c.method} ${c.path} -> ${c.status ?? 'pending'}${c.ms !== undefined ? ` in ${c.ms}ms` : ''}${
        body ? ` ${body}` : ''
      }`,
    );
  }
  const main = page.locator('main').first();
  const tree =
    (await main.count().catch(() => 0)) === 0
      ? '(none on the page)'
      : await main.ariaSnapshot({ timeout: 2000 }).catch((e: unknown) => `not read: ${String(e).split('\n')[0]}`);
  lines.push(`main region:\n${tree.slice(0, treeChars)}`);
  return lines.join('\n');
}

export const test = base.extend<{ failureReport: undefined }>({
  failureReport: [
    async ({ page }, use, testInfo) => {
      const started = Date.now();
      // Contexts that are older than this test (another test's, left open) are listed by address only.
      const browser = page.context().browser();
      const olderContexts = new Set((browser?.contexts() ?? []).filter((c) => c !== page.context()));
      const calls: ApiCall[] = [];
      const open = new Map<object, ApiCall>();
      await page.addInitScript(recordScrolls);
      page.on('request', (r) => {
        const url = new URL(r.url());
        if (!url.pathname.startsWith('/api/')) return;
        const call: ApiCall = { at: Date.now(), method: r.method(), path: url.pathname + url.search };
        open.set(r, call);
        calls.push(call);
        if (calls.length > keptCalls) calls.shift();
      });
      page.on('response', (r) => {
        const call = open.get(r.request());
        if (!call) return;
        open.delete(r.request());
        call.status = r.status();
        call.ms = Date.now() - call.at;
        call.response = r;
      });
      page.on('requestfailed', (r) => {
        const call = open.get(r);
        if (call) call.path += ` (failed: ${r.failure()?.errorText ?? 'unknown'})`;
      });

      await use(undefined);

      if (testInfo.status === testInfo.expectedStatus) return;
      // The test page first, with its API calls; then the other pages of this test (a second user in a lock test);
      // then, by address only, pages that earlier tests left open.
      const contexts = browser?.contexts() ?? [page.context()];
      const others = contexts.flatMap((c) => c.pages()).filter((p) => p !== page);
      const own = others.filter((p) => !olderContexts.has(p.context()));
      const leftOver = others.filter((p) => olderContexts.has(p.context()));
      const pages = [page, ...others];
      const parts: string[] = [`--- the test page\n${await report(page, calls, started)}`];
      for (const [i, p] of own.entries())
        parts.push(`--- another page of this test (${i + 1} of ${own.length})\n${await report(p, undefined, started)}`);
      if (leftOver.length) parts.push(`--- pages earlier tests left open: ${leftOver.map((p) => p.url()).join(', ')}`);
      const title = `${testInfo.project.name} › ${testInfo.titlePath.slice(1).join(' › ')}`;
      const retry = testInfo.retry ? ` (retry #${testInfo.retry})` : '';
      console.log(
        `\n===== Failure report: ${title}${retry} =====\n${pages.length} page(s) open\n${parts.join('\n')}\n===== End of failure report =====\n`,
      );
    },
    { auto: true },
  ],
});
