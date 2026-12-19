// What a tag field reads (D3, D10): a tag in any letter case, a location's label by its LOC: prefix, and words for anything
// else; a pasted list is read whole, and a bag scanned twice is one item.
import { describe, expect, it } from 'vitest';
import { addTags, readScan, readScans } from './tagInput';

describe('readScan', () => {
  it('reads a tag, upper-cased, and nothing for blank text', () => {
    expect(readScan(' e26-00042 ')).toEqual({ kind: 'tag', tag: 'E26-00042' });
    expect(readScan('   ')).toBeUndefined();
  });

  it('reads a location label by its prefix, so a shelf is never taken for a tag', () => {
    expect(readScan('loc:main-gen')).toEqual({ kind: 'location', code: 'MAIN-GEN' });
    expect(readScan('LOC:')).toMatchObject({ kind: 'invalid' });
  });

  it('says why text is no tag: too short, too long, or a character a tag never holds', () => {
    for (const text of ['E26', 'X'.repeat(31), 'E26_0001', 'E26/0001'])
      expect(readScan(text)).toMatchObject({ kind: 'invalid', text, message: expect.stringMatching(/is not a tag/) });
  });
});

describe('readScans and addTags', () => {
  it('reads a pasted list, a tag a line, with commas and spaces between too', () => {
    expect(readScans('E26-1001\r\nE26-1002, LOC:MAIN-GEN;E26-1003  bad').map((s) => s.kind)).toEqual([
      'tag',
      'tag',
      'location',
      'tag',
      'invalid',
    ]);
  });

  it('keeps the order first scanned, each tag once', () => {
    expect(addTags(['E26-1001'], ['E26-1002', 'E26-1001', 'E26-1003'])).toEqual(['E26-1001', 'E26-1002', 'E26-1003']);
  });
});
