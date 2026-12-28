// The static layout rules of roadmap 1.23 (Documents/specs/1.23-field-usable-layout.md, D7, D20, R7, R8), read from the
// files on disk as tokens.test.ts reads the tokens. The theme prototypes (web/src/prototypes/) are not in the app and
// are left out.
import { readdirSync, readFileSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';

const src = resolve(import.meta.dirname, '..');
const web = resolve(src, '..');

const files = readdirSync(src, { recursive: true, encoding: 'utf8' })
  .map((f) => f.replace(/\\/g, '/'))
  .filter((f) => !f.startsWith('prototypes/'));
const read = (f: string) => readFileSync(join(src, f), 'utf8');
const stylesheets = files.filter((f) => f.endsWith('.css'));
const sources = files.filter((f) => /\.(ts|tsx|js|mjs)$/.test(f) && !/\.test\.tsx?$/.test(f) && !f.startsWith('test/'));
const withoutComments = (css: string) => css.replace(/\/\*[\s\S]*?\*\//g, '');

describe('breakpoints (D20)', () => {
  // 40.01 rem is the other side of 40, which three feature stylesheets use.
  const allowed = new Set(['40rem', '52rem', '64rem', '40.01rem']);

  it('reads some stylesheets', () => {
    expect(stylesheets.length).toBeGreaterThan(20);
  });

  it.each(stylesheets)('%s uses only the three breakpoints', (file) => {
    const widths: string[] = [];
    for (const m of withoutComments(read(file)).matchAll(/@media([^{]*)\{/g)) {
      const query = m[1] ?? '';
      for (const w of query.matchAll(/(?:min-|max-)?width\s*(?::|[<>]=?)\s*([\d.]+[a-z%]*)/g)) widths.push(w[1] ?? '');
      for (const w of query.matchAll(/([\d.]+[a-z%]*)\s*[<>]=?\s*width/g)) widths.push(w[1] ?? '');
    }
    expect(widths.filter((w) => !allowed.has(w))).toEqual([]);
  });
});

describe("a screen's layout follows the page's room (roadmap 5.1)", () => {
  // The Recent panel stands beside the page, so the window's width no longer says how much room a screen has: the fall to one
  // column at 64 rem is `@container page (max-width: 52rem)` (AppFrame.module.css). The public features page has no frame.
  const outsideTheFrame = /^features\/features-page\//;
  const screens = stylesheets.filter((f) => /^(features|components)\//.test(f) && !outsideTheFrame.test(f));

  it.each(screens)("%s does not ask for the window's 64 rem", (file) => {
    expect(withoutComments(read(file)).match(/@media[^{]*64rem[^{]*\{/g) ?? []).toEqual([]);
  });

  it.each(stylesheets)('%s asks a container for the page at 52 rem and nothing else', (file) => {
    const asked = withoutComments(read(file)).match(/@container[^{]*\{/g) ?? [];
    expect(asked.filter((q) => q !== '@container page (max-width: 52rem) {')).toEqual([]);
  });

  it('has a container of that name in the frame', () => {
    expect(read('layout/AppFrame.module.css')).toMatch(/container: page \/ inline-size;/);
  });
});

describe('document order is the order on screen (R7)', () => {
  it.each(stylesheets)('%s reorders nothing', (file) => {
    const css = withoutComments(read(file));
    expect(css.match(/(^|[;{\s])order\s*:/g) ?? []).toEqual([]);
    expect(css.match(/(row|column)-reverse/g) ?? []).toEqual([]);
  });
});

describe('online only (R8)', () => {
  // The first is the demo's guided tour: the stop a visitor is at, by name, and never a record (features/tour). offline/trial is the
  // offline trial (roadmap 3.10, PR 4): off unless the host turns it on, it keeps a made-up sentence, sealed, and no record.
  const storageFiles = [
    'features/tour/tourProgress.ts',
    'layout/deviceChoice.ts',
    'layout/maintenanceNotice.ts',
    'layout/releaseNotes.ts',
    'main.tsx',
    'offline/trial/trialStore.ts',
    'theme/preferences.ts',
  ];

  it('uses browser storage only in the seven files that use it today', () => {
    const using = sources.filter((f) => /\b(localStorage|sessionStorage|indexedDB)\b/.test(read(f))).sort();
    expect(using).toEqual(storageFiles);
  });

  it('keeps nothing in the browser’s store for a worker’s files but the app’s own files, for the offline trial', () => {
    const using = sources.filter((f) => /\bcaches\s*[.[]|\bCacheStorage\b/.test(read(f))).sort();
    expect(using).toEqual(['offline/trial/device.ts', 'offline/worker.ts', 'offline/workerRules.ts']);
  });

  // The trial's: the one file that registers the worker, and the manifest it links while its page is open. The server serves neither
  // the worker nor the manifest while the trial is off (ServiceWorkerApiTests). Offline mode's own files take their place in PR 5a.
  const trialFiles = ['public/offline/manifest.webmanifest', 'src/offline/trial/device.ts'];

  it('registers no service worker and links no manifest but for the offline trial', () => {
    // The app's sources, its pages, what it serves as is (public/) and its build configuration.
    const outside = [
      'index.html',
      'prototypes.html',
      'vite.config.ts',
      'package.json',
      ...readdirSync(join(web, 'public'), { recursive: true, withFileTypes: true })
        .filter((e) => e.isFile())
        .map((e) => relative(web, join(e.parentPath, e.name)).replace(/\\/g, '/')),
    ];
    const offenders = [
      ...sources.map((f) => [relative(web, join(src, f)), read(f)] as const),
      ...outside.map((f) => [f, readFileSync(join(web, f), 'utf8')] as const),
    ]
      .filter(
        ([name, text]) =>
          /serviceWorker|rel=["']manifest["']|vite-plugin-pwa|\.webmanifest/.test(text) ||
          /manifest\.json$|\.webmanifest$|(^|\/)sw\.js$/.test(name),
      )
      .map(([name]) => name.replace(/\\/g, '/'))
      .sort();
    expect(offenders).toEqual(trialFiles);
  });

  it('lets no other screen use the offline trial', () => {
    // However it is imported: `from '…'`, for its effects alone, or when it is needed.
    const using = sources.filter(
      (f) => !f.startsWith('offline/') && /\b(from|import)\s*\(?\s*['"`][^'"`]*\/offline\//.test(read(f)),
    );
    expect(using).toEqual(['router.tsx']);
  });
});

describe('the viewport (D7)', () => {
  const html = readFileSync(join(web, 'index.html'), 'utf8');
  const content = /<meta\s+name="viewport"\s+content="([^"]*)"/.exec(html)?.[1] ?? '';

  it('follows the device width and never forbids zooming', () => {
    expect(content).toContain('width=device-width');
    expect(content).not.toMatch(/user-scalable\s*=\s*(no|0)/);
    expect(content).not.toMatch(/maximum-scale/);
  });
});

describe('dialogs keep their buttons (D14)', () => {
  // React Aria's ModalOverlay is wrapped in layout/actionSlot.tsx with a null action slot inside it: a dialog that
  // imported React Aria's own would let a StickyActions inside it send its buttons to the inert page behind.
  const ariaOverlay = /import\s*\{[^}]*\bModalOverlay\b[^}]*\}\s*from\s*['"]react-aria-components['"]/;

  it('finds the wrapper', () => {
    expect(read('layout/actionSlot.tsx')).toMatch(ariaOverlay);
  });

  it.each(sources.filter((f) => f !== 'layout/actionSlot.tsx'))(
    '%s takes ModalOverlay from layout/actionSlot',
    (file) => {
      expect(read(file)).not.toMatch(ariaOverlay);
    },
  );
});
