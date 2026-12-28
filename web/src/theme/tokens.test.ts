// Every direction, in both themes, meets WCAG 2.1 AA contrast for the token pairs components use.
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

// Comments stripped first, so a comment before a rule never becomes part of its selector.
const css = readFileSync(resolve(import.meta.dirname, 'tokens.css'), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '');

/** The custom properties of every rule whose selector list contains exactly this selector. */
function block(selector: string): Record<string, string> {
  const result: Record<string, string> = {};
  const rule = /([^{}]+)\{([^{}]*)\}/g;
  for (const m of css.matchAll(rule)) {
    const selectors = (m[1] ?? '').split(',').map((s) => s.trim().replace(/"/g, "'"));
    if (!selectors.includes(selector)) continue;
    for (const d of (m[2] ?? '').matchAll(/(--[\w-]+)\s*:\s*([^;]+);/g))
      result[d[1] as string] = (d[2] as string).trim();
  }
  return result;
}

function luminance(hex: string): number {
  const v = hex.replace('#', '');
  const [r, g, b] = [0, 2, 4].map((i) => {
    const c = parseInt(v.slice(i, i + 2), 16) / 255;
    return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
  }) as [number, number, number];
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

function contrast(a: string, b: string): number {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x) as [number, number];
  return (hi + 0.05) / (lo + 0.05);
}

const text: [string, string][] = [
  ['--color-text', '--color-canvas'],
  ['--color-text', '--color-surface'],
  ['--color-text', '--color-surface-sunken'],
  // What somebody entered (tokens.css, --color-value): in a field, a read-only field's sunken ground, a fact list on
  // the page or a raised card, and a list's row under the pointer.
  ['--color-value', '--color-canvas'],
  ['--color-value', '--color-surface'],
  ['--color-value', '--color-surface-raised'],
  ['--color-value', '--color-surface-sunken'],
  ['--color-value', '--color-row-hover'],
  ['--color-text-muted', '--color-canvas'],
  ['--color-text-muted', '--color-surface'],
  ['--color-text-muted', '--color-surface-sunken'],
  ['--color-text-muted', '--color-header-bg'],
  ['--color-text-muted', '--color-row-hover'],
  ['--color-text', '--color-row-hover'],
  ['--color-accent-text', '--color-surface-sunken'],
  ['--color-accent-text', '--color-accent-subtle'],
  ['--color-warning', '--color-surface'],
  ['--color-success', '--color-surface'],
  ['--color-success', '--color-success-subtle'],
  ['--color-info', '--color-info-subtle'],
  ['--color-text', '--color-info-subtle'],
  ['--color-accent-text', '--color-canvas'],
  ['--color-accent-text', '--color-surface'],
  ['--color-on-accent', '--color-accent'],
  ['--color-danger', '--color-surface'],
  ['--color-danger', '--color-danger-subtle'],
  ['--color-danger', '--color-row-hover'],
  ['--color-danger', '--color-surface-sunken'],
  // The Sections menu's error counts (components/SectionNav.module.css), the row in focus included.
  ['--color-danger', '--color-surface-raised'],
  ['--color-danger', '--color-accent-subtle'],
  ['--color-text', '--color-danger-subtle'],
  // An active warrant's facts and its link, on the alert box (web/src/features/warrants/warrants.module.css).
  ['--color-text-muted', '--color-danger-subtle'],
  ['--color-accent-text', '--color-danger-subtle'],
  ['--color-text', '--color-warning-subtle'],
  // Undo in the phone's line for a record from the Recent panel (features/recent/recordFields.module.css).
  ['--color-accent-text', '--color-success-subtle'],
  ['--color-nav-text', '--color-nav-bg'],
  ['--color-nav-active-text', '--color-nav-active-bg'],
  ['--status-draft-fg', '--status-draft-bg'],
  ['--status-open-fg', '--status-open-bg'],
  ['--status-closed-fg', '--status-closed-bg'],
  ['--status-archived-fg', '--status-archived-bg'],
  ['--status-voided-fg', '--status-voided-bg'],
  ['--lock-fg', '--lock-bg'],
  // Test mode (roadmap 1G.0): the status mark, and the banner's chip.
  ['--color-test', '--color-test-subtle'],
  ['--color-on-test', '--color-test'],
];

// Filled buttons are identified by their label (text pairs above), so --color-accent itself needs no 3:1 against the
// canvas (WCAG 1.4.11 asks it only of what identifies a component); Night shift's light amber relies on that.
const ui: [string, string][] = [
  ['--color-test', '--color-canvas'],
  ['--color-test', '--color-surface'],
  ['--color-accent-text', '--color-surface-sunken'],
  ['--color-warning', '--color-warning-subtle'],
  ['--color-danger', '--color-danger-subtle'],
  ['--color-border-strong', '--color-surface'],
  // A report's bars (features/reports/reports.module.css) on their chart's surface.
  ['--color-accent-text', '--color-surface'],
  ['--color-focus', '--color-canvas'],
  ['--color-focus', '--color-surface'],
];

describe.each([
  ['night', 'dark'],
  ['night', 'light'],
  ['casefile', 'light'],
  ['casefile', 'dark'],
  ['field', 'light'],
  ['field', 'dark'],
])('%s direction, %s theme', (direction, theme) => {
  const tokens = {
    ...block(`[data-direction='${direction}']`),
    ...block(`[data-direction='${direction}'][data-theme='${theme}']`),
  };

  it.each(text)('%s on %s is at least 4.5:1', (fg, bg) => {
    expect(tokens[fg], fg).toMatch(/^#[0-9a-f]{6}$/i);
    expect(tokens[bg], bg).toMatch(/^#[0-9a-f]{6}$/i);
    expect(contrast(tokens[fg] as string, tokens[bg] as string)).toBeGreaterThanOrEqual(4.5);
  });

  // Not by colour alone: an entry is heavier than the app's words, and never has less contrast than they have.
  it('sets what was entered apart from the app’s own words by weight, with at least their contrast', () => {
    const shared = block(':root');
    expect(Number(tokens['--value-weight'] ?? shared['--value-weight'])).toBeGreaterThanOrEqual(600);
    for (const ground of ['--color-canvas', '--color-surface', '--color-surface-sunken'])
      expect(contrast(tokens['--color-value'] as string, tokens[ground] as string)).toBeGreaterThanOrEqual(
        contrast(tokens['--color-text'] as string, tokens[ground] as string),
      );
  });

  it.each(ui)('%s on %s is at least 3:1', (fg, bg) => {
    expect(contrast(tokens[fg] as string, tokens[bg] as string)).toBeGreaterThanOrEqual(3);
  });
});

/** The custom properties of a rule for exactly this selector inside the `@media` block with exactly this query. */
function mediaBlock(query: string, selector: string): Record<string, string> {
  const start = css.indexOf(`@media ${query} {`);
  if (start < 0) return {};
  // The media block ends at the brace that closes it: count from its opening brace.
  let depth = 0;
  let end = css.indexOf('{', start);
  for (; end < css.length; end++) {
    if (css[end] === '{') depth++;
    else if (css[end] === '}' && --depth === 0) break;
  }
  const body = css.slice(css.indexOf('{', start) + 1, end);
  const result: Record<string, string> = {};
  for (const m of body.matchAll(/([^{}]+)\{([^{}]*)\}/g)) {
    if (
      !(m[1] ?? '')
        .split(',')
        .map((s) => s.trim())
        .includes(selector)
    )
      continue;
    for (const d of (m[2] ?? '').matchAll(/(--[\w-]+)\s*:\s*([^;]+);/g))
      result[d[1] as string] = (d[2] as string).trim();
  }
  return result;
}

/** A length in rem: the tokens give sizes in rem only. */
function rem(value: string | undefined): number {
  const m = /^(\d+(?:\.\d+)?)rem$/.exec(value ?? '');
  if (!m) throw new Error(`not a rem length: ${value}`);
  return Number(m[1]);
}

// Spec 1.23, D8 to D10: with Automatic (no data-density) a touch screen gets 44 px targets and 16 px field text; Touch
// keeps 48 px; Compact never goes under the 24 px of WCAG 2.5.8.
describe('sizes by density', () => {
  const automaticTouch = mediaBlock('(any-pointer: coarse)', ':root:not([data-density])');
  const touch = block(":root[data-density='comfortable']");
  const compact = block(":root[data-density='compact']");
  const sizes = ['--control-height', '--row-height', '--touch-target', '--link-target'];

  it.each(sizes)('%s is at least 2.75 rem with a touch screen under Automatic', (token) => {
    expect(rem(automaticTouch[token])).toBeGreaterThanOrEqual(2.75);
  });

  it.each(sizes)('%s is at least 2.75 rem under Touch', (token) => {
    expect(rem(touch[token])).toBeGreaterThanOrEqual(2.75);
  });

  it.each(['--control-height', '--row-height', '--touch-target'])('%s is at least 1.5 rem under Compact', (token) => {
    expect(rem(compact[token])).toBeGreaterThanOrEqual(1.5);
  });

  it('field text is 1 rem with a touch screen under Automatic and under Touch', () => {
    expect(automaticTouch['--control-font-size']).toBe('1rem');
    expect(touch['--control-font-size']).toBe('1rem');
  });

  it('at a desk, field text is the body size and a standalone link is at least 24 px', () => {
    const root = block(':root');
    expect(root['--control-font-size']).toBe('var(--body-size)');
    expect(rem(root['--link-target'])).toBeGreaterThanOrEqual(1.5);
  });

  it('only Automatic follows the device: the pointer query holds one rule, for :root without a density', () => {
    const start = css.indexOf('@media (any-pointer: coarse) {');
    expect(start).toBeGreaterThan(-1);
    let depth = 0;
    let end = css.indexOf('{', start);
    for (; end < css.length; end++) {
      if (css[end] === '{') depth++;
      else if (css[end] === '}' && --depth === 0) break;
    }
    const body = css.slice(css.indexOf('{', start) + 1, end);
    expect([...body.matchAll(/([^{}]+)\{[^{}]*\}/g)].map((m) => (m[1] ?? '').trim())).toEqual([
      ':root:not([data-density])',
    ]);
  });

  it('no rule sizes a density other than Touch and Compact, so a stored Standard keeps the desk sizes', () => {
    const sizeTokens = ['--control-height', '--row-height', '--touch-target', '--link-target', '--control-font-size'];
    const sized = [...css.matchAll(/([^{}]+)\{([^{}]*)\}/g)]
      .filter((m) => /\[data-density/.test(m[1] ?? '') && !/:not\(\[data-density\]\)/.test(m[1] ?? ''))
      .filter((m) => sizeTokens.some((t) => (m[2] ?? '').includes(`${t}:`)))
      .map((m) => (m[1] ?? '').trim().replace(/"/g, "'"));
    expect(sized.sort()).toEqual([":root[data-density='comfortable']", ":root[data-density='compact']"]);
  });
});
