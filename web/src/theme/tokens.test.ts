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
  ['--color-text', '--color-danger-subtle'],
  // An active warrant's facts and its link, on the alert box (web/src/features/warrants/warrants.module.css).
  ['--color-text-muted', '--color-danger-subtle'],
  ['--color-accent-text', '--color-danger-subtle'],
  ['--color-text', '--color-warning-subtle'],
  ['--color-nav-text', '--color-nav-bg'],
  ['--color-nav-active-text', '--color-nav-active-bg'],
  ['--status-draft-fg', '--status-draft-bg'],
  ['--status-open-fg', '--status-open-bg'],
  ['--status-closed-fg', '--status-closed-bg'],
  ['--status-archived-fg', '--status-archived-bg'],
  ['--status-voided-fg', '--status-voided-bg'],
  ['--lock-fg', '--lock-bg'],
];

// Filled buttons are identified by their label (text pairs above), so --color-accent itself needs no 3:1 against the
// canvas (WCAG 1.4.11 asks it only of what identifies a component); Night shift's light amber relies on that.
const ui: [string, string][] = [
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

  it.each(ui)('%s on %s is at least 3:1', (fg, bg) => {
    expect(contrast(tokens[fg] as string, tokens[bg] as string)).toBeGreaterThanOrEqual(3);
  });
});
