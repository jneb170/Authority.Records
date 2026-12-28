// Takes the pictures inside Help (web/src/features/help/pictures.ts) from a local demo, each in the light theme and in the
// dark one, since Help shows a picture in the reader's theme. Only where a picture finds the place on a busy screen faster
// than words do. Run it again when a screen it opens changes, then look at the two Help pages and commit the files: their
// sizes and descriptions are in pictures.ts.
//
//   scripts/run-local-demo.sh --fresh
//   node scripts/demo-browser/help-pictures.js            # or only some: help-pictures.js report-top
//
// A demo visitor takes them, so they show only the demo's made-up people and the records it seeds.
const path = require('path');
const { picture } = require('./pictures');

const OUT = path.join(__dirname, '../../web/src/features/help/pictures');
// The seeded draft that still owes its family violence section (DemoFamilyViolence.cs).
const DRAFT = '/app/incidents/by-number/10015';
// The seeded report that waits for a review (the graffiti on the park's restroom).
const WAITING = '26-004590';

// Narrower than a desk, so the words stay legible at the width Help shows a picture.
const screen = { width: 720, height: 900, scale: 2 };

/** The part of the page from the top of one element to the bottom of another, with a little room around it. */
async function from(first, last, room = 8) {
  const [a, b] = [await first.boundingBox(), await last.boundingBox()];
  const scrolled = await first.page().evaluate(() => ({ x: window.scrollX, y: window.scrollY }));
  const left = Math.min(a.x, b.x);
  return {
    clip: {
      x: left + scrolled.x - room,
      y: a.y + scrolled.y - room,
      width: Math.max(a.x + a.width, b.x + b.width) - left + 2 * room,
      height: b.y + b.height - a.y + 2 * room,
    },
  };
}

const shots = {
  // "Start an incident report": who, what, when and where at the top, and what the draft still needs under it.
  'report-top': {
    route: DRAFT,
    height: 1200, // tall enough that the bar at the bottom of the screen lies under the list, not over it
    prepare: (page) =>
      // The record's card is the third box around its heading (components/RecordHeader); the list is the part named "readiness".
      from(page.getByRole('heading', { level: 1 }).locator('xpath=ancestor::div[3]'), page.locator('#readiness')),
  },
  // "Approve or return a report": the panel a reviewer decides in.
  'review-panel': {
    route: '/app/incidents',
    prepare: async (page) => {
      await page.getByRole('row', { name: new RegExp(WAITING) }).click();
      const panel = page.getByRole('region', { name: /^Supervisor review/ });
      await panel.getByRole('button', { name: 'Approve' }).waitFor();
      return panel;
    },
  },
};

(async () => {
  const wanted = process.argv.slice(2);
  const unknown = wanted.filter((name) => !shots[name]);
  if (unknown.length) throw new Error(`No picture named ${unknown.join(', ')}. There are: ${Object.keys(shots).join(', ')}`);
  for (const [name, shot] of Object.entries(shots)) {
    if (wanted.length && !wanted.includes(name)) continue;
    for (const colorScheme of ['light', 'dark']) {
      await picture({ ...screen, ...shot, colorScheme, file: path.join(OUT, `${name}-${colorScheme}.webp`) });
    }
  }
})().catch((e) => {
  console.error(e.message);
  process.exit(1);
});
