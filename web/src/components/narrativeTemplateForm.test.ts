import { describe, expect, it } from 'vitest';
import { checkTemplate, offeredFor, parseCodes, preview, templateLimits } from './narrativeTemplateForm';

describe('parseCodes', () => {
  it('reads commas, spaces and lines, upper-cases and keeps each once', () => {
    expect(parseCodes('220, 23h\n13a  220;')).toEqual(['220', '23H', '13A']);
    expect(parseCodes('   ')).toEqual([]);
  });
});

describe('checkTemplate', () => {
  const ok = { name: 'Burglary', codes: '220', text: 'Entry:' };

  it('accepts a name and text, with or without codes', () => {
    expect(checkTemplate(ok)).toEqual({});
    expect(checkTemplate({ ...ok, codes: '' })).toEqual({});
  });

  it('asks for a name and text, and keeps within the limits', () => {
    expect(checkTemplate({ ...ok, name: ' ' }).name).toBeDefined();
    expect(checkTemplate({ ...ok, text: '\n ' }).text).toBeDefined();
    expect(checkTemplate({ ...ok, name: 'n'.repeat(templateLimits.name + 1) }).name).toBeDefined();
    expect(checkTemplate({ ...ok, text: 'x'.repeat(templateLimits.text + 1) }).text).toBeDefined();
    const many = Array.from({ length: templateLimits.codes + 1 }, (_, i) => `C${i}`).join(',');
    expect(checkTemplate({ ...ok, codes: many }).codes).toBeDefined();
  });
});

describe('preview', () => {
  it('joins lines and cuts a long text', () => {
    expect(preview('Entry:\n[how]\n\nScene:')).toEqual({ start: 'Entry: / [how] / Scene:', isCut: false });
    const long = preview('x'.repeat(300));
    expect([long.start.length, long.isCut]).toEqual([161, true]);
  });
});

describe('offeredFor', () => {
  it('names the codes, or says every report', () => {
    expect(offeredFor(['220', '23H'])).toBe('Offense codes: 220, 23H');
    expect(offeredFor([])).toBe('Offered for every report');
  });
});
