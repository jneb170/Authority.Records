import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

// The committed release notes: the newest release is first and is "the version" the panel compares with.
describe('web/public/release-notes.json', () => {
  const notes = JSON.parse(readFileSync(resolve(import.meta.dirname, '../../public/release-notes.json'), 'utf8')) as {
    releases: { version: string; date: string; title: string; items: string[] }[];
  };

  it('has releases, each with a title and items, with unique versions', () => {
    expect(notes.releases.length).toBeGreaterThan(0);
    for (const r of notes.releases) {
      expect(r.title).not.toBe('');
      expect(r.items.length).toBeGreaterThan(0);
    }
    expect(new Set(notes.releases.map((r) => r.version)).size).toBe(notes.releases.length);
  });

  it('lists the newest release first', () => {
    const dates = notes.releases.map((r) => r.date);
    expect(dates).toEqual([...dates].sort().reverse());
  });
});
