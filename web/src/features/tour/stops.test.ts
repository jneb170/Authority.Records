// The stops as a list: each opens a screen but the one said in words, their words stay short, and every part of a
// screen a stop points at is a heading that screen has.
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { stops, type TourStop } from './stops';

const all: readonly TourStop[] = stops;

describe('the tour’s stops', () => {
  it('have names of their own', () => {
    expect(new Set(all.map((s) => s.id)).size).toBe(all.length);
    expect(new Set(all.map((s) => s.title)).size).toBe(all.length);
  });

  it('each open a screen, but the last, which is said in words', () => {
    for (const stop of all.slice(0, -1)) expect(stop.screen && stop.find, stop.id).toBeTruthy();
    expect(all.at(-1)).not.toHaveProperty('screen');
    expect(all.at(-1)).not.toHaveProperty('find');
  });

  // On a phone the words share the screen with the page they describe.
  it.each(all.map((s) => [s.id, s.text] as const))('%s is said in 180 characters or fewer', (_, text) => {
    expect(text.length).toBeLessThanOrEqual(180);
  });

  // A heading renamed on its screen would leave the stop pointing at nothing, silently.
  const features = join(__dirname, '..');
  const sources = (dir: string) =>
    readdirSync(join(features, dir), { recursive: true, withFileTypes: true })
      .filter((f) => f.isFile() && /\.tsx?$/.test(f.name) && !/\.test\./.test(f.name))
      .map((f) => readFileSync(join(f.parentPath, f.name), 'utf8'))
      .join('\n');
  const screens: Record<string, string> = { report: 'incidents', case: 'cases', evidence: 'evidence' };
  it.each(all.filter((s) => s.section).map((s) => [s.section ?? '', s.screen ?? ''] as const))(
    'the part %s is a heading of the %s screen',
    (section, screen) => {
      const area = screens[screen];
      expect(area, `the folder of the ${screen} screen`).toBeDefined();
      // Written out, or made from its card's id as the case screen's are (`${id}-title`, CaseSections.tsx).
      const made = section.endsWith('-title') ? `|id="${section.slice(0, -'-title'.length)}"` : '';
      expect(sources(area ?? '')).toMatch(new RegExp(`["'\`]${section}["'\`]${made}`));
    },
  );
});
