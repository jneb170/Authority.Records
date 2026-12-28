// Layout checks of roadmap 1.23 (Documents/specs/1.23-field-usable-layout.md, "The rules"), run by the axe crawl
// (a11y.js) on the React app's page states, and the debt list they are classified against (layout-baseline.json).
//
//   R1  no sideways scroll, nothing cut off (every profile, and the 320 px floor)
//   R2  target size: 44x44 px at the touch profiles, 24x24 px everywhere (a link with other text on its line is exempt)
//   R3  field text at least 16 px at the touch profiles
//   R4  an open dialog lies inside the viewport and keeps its last button in view or scrolls its body
//   R5  the header and whatever is stuck to the top or bottom of `main` cover at most 25% of the viewport's height
//
// R6 and R7 are Playwright tests and R8 a Vitest test (the spec's "The rules"). Everything below but `measureInPage`
// runs in Node and is pure, so `layout-checks.test.js` tests it without the demo.
//
// Debt entries (layout-baseline.json, D4): { "rule": "R1".."R5", "route": "<page pattern, * wildcard>",
//   "profile": "<optional profile name, or a list of them; none means every profile>",
//   "target": "<optional substring of the finding's target>", "reason": "<why it fails today>",
//   "clearedBy": "<item> PR <n>" }.
// The route pattern is matched as the axe baseline's is: the route plus "#modify" or "#<as>". A finding no entry covers
// fails the run; so does an entry that covers nothing at a profile the run checked its rule at, on a run of the whole
// page list. An entry may be narrowed or deleted, never added, except for a screen another item lands.
const fs = require('fs');

// D1: the small common size of each class, all with a touch screen but the desk's. The floor is checked for R1 only,
// by the phone profile's pass resizing to it (a11y.js), never as a crawl of its own.
const PROFILES = [
  { name: 'desktop', width: 1280, height: 800, hasTouch: false, checks: ['axe', 'layout'] },
  { name: 'laptop', width: 1366, height: 768, hasTouch: true, checks: ['layout'] },
  { name: 'tablet-landscape', width: 1024, height: 768, hasTouch: true, checks: ['layout'] },
  { name: 'tablet-portrait', width: 768, height: 1024, hasTouch: true, checks: ['layout'] },
  { name: 'phone', width: 390, height: 844, hasTouch: true, checks: ['axe', 'layout'] },
];
const FLOOR = { name: 'floor', width: 320, height: 640, hasTouch: true };
const RULES = ['R1', 'R2', 'R3', 'R4', 'R5'];
const PROFILE_NAMES = [...PROFILES.map((p) => p.name), FLOOR.name];

/** The rules checked at a profile: R1 alone at the floor, R3 only where a touch screen is present. */
function rulesAt(profileName) {
  if (profileName === FLOOR.name) return ['R1'];
  const profile = PROFILES.find((p) => p.name === profileName);
  if (!profile) throw new Error(`Unknown profile: ${profileName}`);
  return RULES.filter((r) => r !== 'R3' || profile.hasTouch);
}

const globToRegex = (g) => new RegExp(`^${g.split('*').map((s) => s.replace(/[.+?^${}()|[\]\\]/g, '\\$&')).join('.*')}$`);
const CLEARED_BY = /^\S+ PR \d+[a-z]?$/;
const KEYS = ['rule', 'route', 'profile', 'target', 'reason', 'clearedBy'];

/**
 * Reads and checks the debt list. Returns { entries, errors }: an entry with an unknown rule or profile, no route,
 * no reason or no `clearedBy` in the form "<item> PR <n>" is refused (an error), so the run fails before it starts.
 */
function parseBaseline(json) {
  const errors = [];
  const raw = Array.isArray(json?.entries) ? json.entries : [];
  if (json && json.entries !== undefined && !Array.isArray(json.entries)) errors.push('"entries" is not a list');
  const entries = raw.map((e, i) => {
    if (!e || typeof e !== 'object' || Array.isArray(e)) {
      errors.push(`entry ${i + 1}: not an object`);
      return { rule: null, route: '', profiles: null, routeRe: /^$/, hits: {} };
    }
    const where = `entry ${i + 1} (${e.rule} ${e.route})`;
    if (!RULES.includes(e.rule)) errors.push(`${where}: unknown rule; use one of ${RULES.join(', ')}`);
    if (typeof e.route !== 'string' || !e.route) errors.push(`${where}: no route`);
    for (const k of Object.keys(e)) if (!KEYS.includes(k)) errors.push(`${where}: unknown key "${k}"`);
    const profiles = e.profile === undefined ? null : [].concat(e.profile);
    if (profiles && profiles.length === 0) errors.push(`${where}: an empty profile list covers nothing; leave "profile" out for every profile`);
    for (const p of profiles || []) if (!PROFILE_NAMES.includes(p)) errors.push(`${where}: unknown profile ${p}`);
    const known = (profiles || PROFILE_NAMES).filter((p) => PROFILE_NAMES.includes(p));
    if (RULES.includes(e.rule) && known.length && !known.some((p) => rulesAt(p).includes(e.rule))) {
      errors.push(`${where}: ${e.rule} is not checked at ${known.join(', ')}`);
    }
    if (typeof e.reason !== 'string' || !e.reason.trim()) errors.push(`${where}: no reason`);
    if (typeof e.clearedBy !== 'string' || !CLEARED_BY.test(e.clearedBy)) {
      errors.push(`${where}: no clearedBy; name the PR that clears it, as "<item> PR <n>" (D4)`);
    }
    return { ...e, profiles, routeRe: globToRegex(typeof e.route === 'string' ? e.route : ''), hits: {} };
  });
  return { entries, errors };
}

function loadBaseline(file) {
  if (!fs.existsSync(file)) return { entries: [], errors: [] };
  let json;
  try {
    json = JSON.parse(fs.readFileSync(file, 'utf8'));
  } catch (e) {
    return { entries: [], errors: [`not valid JSON: ${e.message}`] };
  }
  return parseBaseline(json);
}

const covers = (e, f) => e.rule === f.rule && (!e.profiles || e.profiles.includes(f.profile))
  && e.routeRe.test(f.page) && (!e.target || f.target.includes(e.target));

/**
 * Classifies findings ({ rule, profile, page, target, detail }) against the entries.
 * `crawled` maps each profile this run measured to the page keys it measured there; `listed` holds the keys of every
 * page in the crawl's list, crawled here or not; `fullRun` is false when only some pages were crawled, and then no
 * entry is judged stale. Returns { fresh, stale }: findings no entry covers, and entries that cover nothing at a
 * profile where the run checked their rule and crawled a page their route matches (or, for a route that matches no
 * page of the list, at every profile it checked), each with that profile.
 */
function classify(findings, entries, crawled, fullRun = true, listed = []) {
  for (const e of entries) e.hits = {};
  const fresh = [];
  for (const f of findings) {
    const covering = entries.filter((e) => covers(e, f));
    for (const e of covering) e.hits[f.profile] = (e.hits[f.profile] || 0) + 1;
    if (!covering.length) fresh.push(f);
  }
  const stale = [];
  if (fullRun) {
    const all = [...new Set([...listed, ...Object.values(crawled).flat()])];
    for (const e of entries) {
      const matchedSomewhere = all.some((k) => e.routeRe.test(k));
      for (const [profile, keys] of Object.entries(crawled)) {
        if (e.profiles && !e.profiles.includes(profile)) continue;
        if (!rulesAt(profile).includes(e.rule)) continue;
        // A listed page the run skips at this profile by design (the admin's at a layout-only profile) leaves it unjudged.
        if (matchedSomewhere && !keys.some((k) => e.routeRe.test(k))) continue;
        if (!e.hits[profile]) stale.push({ rule: e.rule, route: e.route, target: e.target, profile, clearedBy: e.clearedBy });
      }
    }
  }
  return { fresh, stale };
}

/** Counts by rule and profile, for the report (the later 1.23 PRs are measured against them). */
function countByRuleAndProfile(findings) {
  const counts = {};
  for (const f of findings) {
    const row = counts[f.rule] ||= {};
    row[f.profile] = (row[f.profile] || 0) + 1;
  }
  return counts;
}

/**
 * Runs in the page (page.evaluate). `rules` is the list to check, `touch` whether the profile has a touch screen.
 * Returns findings { rule, target, detail }. Scrolls the document for R5 and puts it back.
 */
function measureInPage({ rules, touch }) {
  const out = [];
  const vw = window.innerWidth;
  const vh = window.innerHeight;
  const style = (el) => getComputedStyle(el);
  const tiny = (r) => r.width <= 1 || r.height <= 1;
  // Hidden from sight: the element, or an ancestor that clips its content, is 1 px or less (React Aria's hidden
  // select and checkbox input, the skip link at rest).
  const clippedAway = (el) => {
    if (tiny(el.getBoundingClientRect())) return true;
    for (let a = el.parentElement; a && a !== document.body; a = a.parentElement) {
      const s = getComputedStyle(a);
      if ((s.overflowX !== 'visible' || s.overflowY !== 'visible' || s.clip !== 'auto') && tiny(a.getBoundingClientRect())) return true;
    }
    return false;
  };
  const shown = (el) => {
    if (!el.isConnected) return false;
    if (typeof el.checkVisibility === 'function' && !el.checkVisibility({ visibilityProperty: true, opacityProperty: false })) return false;
    const r = el.getBoundingClientRect();
    return r.width > 0 || r.height > 0;
  };
  // A target that holds across runs and data: the tag, role, type, an id the app chose (not React Aria's), the
  // stylesheet's own class name (CSS Modules build `_<name>_<hash>_<n>`), and an accessible name: the label, or the
  // text of a control, never the text of a box, which would hold record data.
  const INTERACTIVE = 'a, button, input, select, textarea, summary, label, [role="button"], [role="link"], [role="checkbox"], [role="radio"], [role="switch"], [role="tab"], [role="option"], [role="menuitem"], [role="columnheader"]';
  const describe = (el) => {
    const tag = el.tagName.toLowerCase();
    const role = el.getAttribute('role');
    const type = tag === 'input' ? el.getAttribute('type') || 'text' : null;
    const id = el.id && !/^react-aria|_r_/.test(el.id) ? `#${el.id}` : '';
    const cls = [...el.classList].map((c) => /^_(.+)_[0-9a-z]{5}_\d+$/.exec(c)?.[1]).find(Boolean);
    const labelledBy = (el.getAttribute('aria-labelledby') || '').split(/\s+/).map((i) => (i && document.getElementById(i)?.textContent) || '').join(' ');
    const text = el.matches(INTERACTIVE) ? el.textContent : '';
    const name = (el.getAttribute('aria-label') || labelledBy.trim() || el.getAttribute('name') || text || '')
      .replace(/\s+/g, ' ').trim().slice(0, 40);
    return `${tag}${role ? `[role=${role}]` : ''}${type ? `[type=${type}]` : ''}${id}${cls ? `.${cls}` : ''}${name ? ` "${name}"` : ''}`;
  };
  const add = (rule, el, detail) => out.push({ rule, target: describe(el), detail, html: el.outerHTML.slice(0, 200) });

  const dialogs = [...document.querySelectorAll('[role="dialog"], [role="alertdialog"]')].filter(shown);
  // React Aria's modals make the page behind them inert (`inert` on its root) rather than marking themselves modal.
  const modal = dialogs.some((d) => d.getAttribute('aria-modal') === 'true' || d.closest('[data-react-aria-top-layer]') || d.closest('[aria-modal="true"]'))
    || (dialogs.length > 0 && !!document.querySelector('[inert]'));
  // With a modal open, the page behind it is inert and was measured on its own state: only the dialogs count.
  // The elements a rule measures: inside an open dialog, and, unless a modal covers the page, inside `main`, the
  // header or the navigation. Anything else (a portalled popover's list, the skip link) is not measured.
  const scope = modal ? '[role="dialog"], [role="alertdialog"]' : 'main, header, nav, [role="dialog"], [role="alertdialog"]';
  const within = (selector) => [...document.querySelectorAll(selector)]
    .filter((el) => el.closest(scope) && !el.closest('[inert], [aria-hidden="true"]'));
  const inScrollRegion = (el) => !!el.closest('[data-layout-scroll]');

  if (rules.includes('R1')) {
    const doc = document.scrollingElement || document.documentElement;
    if (doc.scrollWidth > doc.clientWidth + 1) {
      out.push({ rule: 'R1', target: 'document', detail: `scrolls sideways: ${doc.scrollWidth} px of content in ${doc.clientWidth}`, html: '' });
    }
    for (const el of within('*')) {
      // A field scrolls its own value; a scroll region's content is meant to be wider than it.
      if (inScrollRegion(el) || el.matches('input, textarea, select')) continue;
      const s = style(el);
      const scrollsSideways = s.overflowX === 'auto' || s.overflowX === 'scroll';
      if (s.overflowX !== 'hidden' && s.overflowX !== 'clip' && !scrollsSideways) continue;
      if (!shown(el)) continue;
      if (clippedAway(el)) continue;
      if (el.scrollWidth <= el.clientWidth + 1) continue;
      // An ellipsis line cuts text, which is allowed (D16); a control it cuts is not: a link or button inside it
      // that reaches past its edge fails (1.23 PR 5).
      if (s.textOverflow === 'ellipsis' && s.whiteSpace.startsWith('nowrap')) {
        const edge = el.getBoundingClientRect();
        const cut = [...el.querySelectorAll(INTERACTIVE)].find((c) => {
          if (!shown(c) || clippedAway(c)) return false;
          const r = c.getBoundingClientRect();
          return r.right > edge.right + 1 || r.left < edge.left - 1;
        });
        if (cut) add('R1', el, `cuts off a control: ${describe(cut)}`);
        continue;
      }
      // A box that scrolls sideways is allowed only as a labelled, focusable scroll region (R1 (c), D17).
      if (scrollsSideways) add('R1', el, `scrolls sideways outside a [data-layout-scroll] region: ${el.scrollWidth} px in ${el.clientWidth}`);
      else add('R1', el, `cuts off its content: ${el.scrollWidth} px in ${el.clientWidth}`);
    }
    for (const region of document.querySelectorAll('[data-layout-scroll]')) {
      if (!shown(region)) continue;
      const labelled = region.hasAttribute('aria-label') || region.hasAttribute('aria-labelledby');
      if (region.tabIndex < 0 || !labelled) add('R1', region, 'a scroll region must be focusable and labelled');
    }
  }

  if (rules.includes('R2')) {
    const min = touch ? 44 : 24;
    const TARGETS = [
      'a[href]', 'button', 'input:not([type="hidden"])', 'select', 'textarea', 'summary',
      '[role="button"]', '[role="link"]', '[role="checkbox"]', '[role="radio"]', '[role="switch"]', '[role="tab"]',
      '[role="option"]', '[role="menuitem"]', '[role="menuitemcheckbox"]', '[role="menuitemradio"]',
      '[role="row"][data-href]', '[role="columnheader"][aria-sort]', 'th[aria-sort]',
    ].join(', ');
    // A link is exempt when text outside it shares its line (a link inside a sentence, or beside other text).
    const CONTROLS = 'a[href], button, select, textarea, summary, [role="button"], [role="link"], [role="tab"], [role="menuitem"]';
    const textBeside = (el, r) => {
      let block = el.parentElement;
      while (block && style(block).display.startsWith('inline')) block = block.parentElement;
      if (!block) return false;
      const walker = document.createTreeWalker(block, NodeFilter.SHOW_TEXT);
      const range = document.createRange();
      for (let n = walker.nextNode(); n; n = walker.nextNode()) {
        // Another link's or control's label is not text beside it: a row of links is a row of targets.
        if (el.contains(n) || !n.textContent.trim() || n.parentElement?.closest(CONTROLS)) continue;
        range.selectNodeContents(n);
        for (const t of range.getClientRects()) {
          if (t.width > 0 && t.bottom > r.top + 1 && t.top < r.bottom - 1) return true;
        }
      }
      return false;
    };
    const seen = new Set();
    for (const el of within(TARGETS)) {
      if (el.disabled || el.getAttribute('aria-disabled') === 'true' || el.closest('[aria-hidden="true"]')) continue;
      let box = el;
      // A checkbox or radio takes the tap on its label (React Aria hides the input itself).
      if (el.matches('input[type="checkbox"], input[type="radio"]')) box = el.closest('label') || (el.id && document.querySelector(`label[for="${CSS.escape(el.id)}"]`)) || el;
      if (seen.has(box) || !shown(box)) continue;
      seen.add(box);
      if (clippedAway(box)) continue;
      const r = box.getBoundingClientRect();
      if (r.width + 0.01 >= min && r.height + 0.01 >= min) continue;
      const link = el.matches('a[href], [role="link"]');
      if (link && textBeside(el, r)) continue;
      add('R2', box, `${Math.round(r.width)}x${Math.round(r.height)} px, under ${min}x${min}`);
    }
  }

  if (rules.includes('R3') && touch) {
    for (const el of within('input, select, textarea')) {
      if (el.matches('input[type="checkbox"], input[type="radio"], input[type="hidden"], input[type="range"], input[type="file"], input[type="color"]')) continue;
      if (el.closest('[aria-hidden="true"]') || !shown(el) || clippedAway(el)) continue;
      const size = parseFloat(style(el).fontSize);
      if (size + 0.01 < 16) add('R3', el, `field text ${size} px, under 16`);
    }
  }

  if (rules.includes('R4')) {
    for (const d of dialogs) {
      // The box a person sees: the dialog, clipped by any ancestor that scrolls it (a modal's wrapper may scroll).
      let r = d.getBoundingClientRect();
      let top = r.top; let bottom = r.bottom;
      for (let a = d.parentElement; a && a !== document.body; a = a.parentElement) {
        const oy = style(a).overflowY;
        if (oy === 'visible') continue;
        const ar = a.getBoundingClientRect();
        top = Math.max(top, ar.top); bottom = Math.min(bottom, ar.bottom);
      }
      if (r.left < -1 || top < -1 || r.right > vw + 1 || bottom > vh + 1) {
        add('R4', d, `${Math.round(r.width)}x${Math.round(bottom - top)} px at ${Math.round(r.left)},${Math.round(top)} leaves the ${vw}x${vh} viewport`);
        continue;
      }
      const buttons = [...d.querySelectorAll('button, [role="button"]')].filter((b) => shown(b) && !clippedAway(b));
      const last = buttons[buttons.length - 1];
      if (!last) continue;
      const b = last.getBoundingClientRect();
      if (b.top >= top - 1 && b.bottom <= bottom + 1) continue;
      // Out of view: a body inside the dialog must scroll it into view. Neither a wrapper that scrolls the whole dialog
      // nor the dialog's own box scrolling keeps the buttons in view: the box's button row is stuck to its bottom edge
      // (web/src/components/dialog.module.css, 1.23 PR 4), so a row that scrolls away with the box fails here.
      const scrolls = [...d.querySelectorAll('*')].some((el) => {
        const oy = style(el).overflowY;
        return (oy === 'auto' || oy === 'scroll') && el.scrollHeight > el.clientHeight + 1 && el.contains(last);
      });
      if (!scrolls) add('R4', d, `its last button is out of view (${Math.round(b.top)} px, the dialog shows ${Math.round(top)} to ${Math.round(bottom)}) and its body does not scroll it`);
    }
  }

  if (rules.includes('R5') && dialogs.length === 0) {
    const doc = document.scrollingElement || document.documentElement;
    const before = doc.scrollTop;
    doc.scrollTop = Math.max(0, (doc.scrollHeight - doc.clientHeight) / 2);
    const intervals = [];
    const header = [...document.querySelectorAll('header')].find((h) => !h.closest('main') && shown(h));
    const take = (el) => {
      const r = el.getBoundingClientRect();
      const top = Math.max(0, r.top);
      const bottom = Math.min(vh, r.bottom);
      if (bottom > top && !tiny(r)) intervals.push([top, bottom, el]);
    };
    if (header) take(header);
    const main = document.querySelector('main');
    // Only a bar across the frame's column counts (the action slot), not a side column that sticks (an aside).
    const across = main ? main.getBoundingClientRect().width / 2 : 0;
    for (const el of main ? main.querySelectorAll('*') : []) {
      const s = style(el);
      if (s.position !== 'sticky' && s.position !== 'fixed') continue;
      if (!shown(el)) continue;
      const r = el.getBoundingClientRect();
      if (r.width < across) continue;
      if (s.position === 'fixed') { take(el); continue; }
      const topEdge = s.top !== 'auto' ? parseFloat(s.top) : null;
      const bottomEdge = s.bottom !== 'auto' ? parseFloat(s.bottom) : null;
      const stuckTop = topEdge !== null && Math.abs(r.top - topEdge) <= 1;
      const stuckBottom = bottomEdge !== null && Math.abs(vh - r.bottom - bottomEdge) <= 1;
      if (stuckTop || stuckBottom) take(el);
    }
    // The lock's lapse warning is short-lived and is not counted (D15): its span inside a counted box is cut out. It is a
    // polite status marked data-lapse-warning (web/src/locks/LockBanner.tsx); an alert is left out the same way.
    const merge = (list) => {
      const merged = [];
      for (const [top, bottom] of [...list].sort((a, b) => a[0] - b[0])) {
        const last = merged[merged.length - 1];
        if (last && top <= last[1]) last[1] = Math.max(last[1], bottom); else merged.push([top, bottom]);
      }
      return merged;
    };
    const alerts = merge(intervals.flatMap(([, , box]) => [...box.querySelectorAll('[role="alert"], [data-lapse-warning]')]
      .filter(shown).map((a) => a.getBoundingClientRect()).map((a) => [Math.max(0, a.top), Math.min(vh, a.bottom)])
      .filter(([t, b]) => b > t)));
    let covered = 0;
    for (const [top, bottom] of merge(intervals)) {
      covered += bottom - top;
      for (const [at, ab] of alerts) covered -= Math.max(0, Math.min(bottom, ab) - Math.max(top, at));
    }
    doc.scrollTop = before;
    if (covered > vh * 0.25 + 1) {
      out.push({
        rule: 'R5', target: 'frame edges',
        detail: `the header and stuck boxes cover ${Math.round(covered)} px of ${vh} (${Math.round((covered / vh) * 100)}%): ${intervals.map((i) => describe(i[2])).join(', ')}`,
        html: '',
      });
    }
  }
  return out;
}

module.exports = {
  PROFILES, FLOOR, RULES, rulesAt, parseBaseline, loadBaseline, classify, countByRuleAndProfile, measureInPage, globToRegex,
};
