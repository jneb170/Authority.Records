// Takes the pictures on the public features page (web/src/features/features-page/, /app/features) from a local demo, as the
// role each one is about. Run it again when a screen it opens changes, then look at the page and commit the files: their
// names, sizes and descriptions are in web/src/features/features-page/pictures.ts.
//
//   Authentication__RequireMfa=false scripts/run-local-demo.sh --fresh
//   node scripts/demo-browser/features-pictures.js            # or only some: features-pictures.js home-clerk matches
//
// The dispatch calls come in some seconds after a fresh start, and the year of history, which Home counts, in about five
// minutes: wait for it, since the first sign-in as the administrator, which this does, can stop it. It makes its two accounts itself, on a local instance only
// (pictures.js).
const path = require('path');
const { clerkAndOfficer, loaded, picture } = require('./pictures');

const OUT = path.join(__dirname, '../../web/src/features/features-page/pictures');
const REPORT = '/app/incidents/by-number/10000'; // the burglary, 26-004512
const PROTECTED = '/app/incidents/by-number/10014'; // the stalking report, 26-004596, whose victim chose a pseudonym

const desk = { width: 1280, height: 800, scale: 1.25 };
// Read beside its neighbour at half the page's width: a smaller screen, without the side menu, keeps its words legible.
const half = { width: 800, height: 600, scale: 2 };
const phone = { width: 390, height: 780, scale: 2, hasTouch: true };

/** The set-up page of the demo's live dispatch connection. */
async function openNorthline(page, link) {
  await page.getByRole('row', { name: /^Northline CAD(?! upgrade)/ }).click();
  await page.getByRole('link', { name: link }).click();
  await loaded(page);
}

/** Puts an element at the top of the screen, clear of the header that stays there. */
async function toTop(locator) {
  await locator.evaluate((e) => {
    e.scrollIntoView({ block: 'start' });
    window.scrollBy(0, -24);
  });
}

const shots = ({ clerk, officer }) => ({
  'report-desk': { account: clerk, route: REPORT, ...desk },
  'report-phone': { account: officer, route: REPORT, ...phone },
  'home-officer': { account: officer, route: '/app/start', ...desk },
  'home-clerk': { account: clerk, route: '/app/start', ...desk },
  matches: {
    route: '/app/admin/interfaces', ...half,
    prepare: async (page) => {
      await openNorthline(page, 'See the fields');
      const drawing = page.locator('details', { hasText: 'Show the matches as a picture' });
      await drawing.locator('summary').click();
      return drawing.locator('> div');
    },
  },
  'match-fields': {
    route: '/app/admin/interfaces', ...half,
    prepare: async (page) => {
      await openNorthline(page, 'See the fields');
      await toTop(page.getByRole('heading', { name: 'Our fields' }));
    },
  },
  'match-codes': {
    route: '/app/admin/interfaces', ...half,
    prepare: async (page) => {
      await openNorthline(page, 'See the codes');
      await toTop(page.getByRole('heading', { name: 'Who sees a call of this type' }));
    },
  },
  'release-copy': {
    route: '/app/release', ...half,
    prepare: async (page) => {
      await page.getByRole('row', { name: /R-2026-000001/ }).click();
      await page.getByRole('link', { name: /^Copy 1/ }).click();
      await loaded(page);
      // The rows below it show a name struck through and what the law withholds.
      await toTop(page.getByRole('listitem', { name: /^Reporting officer/ }));
    },
  },
  'protected-officer': { account: officer, route: PROTECTED, ...half, prepare: (page) => toTop(narratives(page)) },
  'protected-clerk': { account: clerk, route: PROTECTED, ...half, prepare: (page) => toTop(narratives(page)) },
});
const narratives = (page) => page.getByRole('heading', { name: 'Narratives', exact: true });

(async () => {
  const accounts = await clerkAndOfficer();
  const all = shots(accounts);
  const wanted = process.argv.slice(2);
  const unknown = wanted.filter((name) => !all[name]);
  if (unknown.length) throw new Error(`No picture named ${unknown.join(', ')}. There are: ${Object.keys(all).join(', ')}`);
  for (const [name, shot] of Object.entries(all)) {
    if (!wanted.length || wanted.includes(name)) await picture({ ...shot, file: path.join(OUT, `${name}.webp`) });
  }
})().catch((e) => {
  console.error(e.message);
  process.exit(1);
});
