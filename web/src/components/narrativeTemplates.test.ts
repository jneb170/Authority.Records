import { describe, expect, it } from 'vitest';
import { insertTemplate, templateLabel } from './narrativeTemplates';

describe('insertTemplate', () => {
  it('becomes the text of an empty narrative', () => {
    expect(insertTemplate('', 'Entry:\n[how]', 0, 0)).toEqual({ content: 'Entry:\n[how]', caret: 12 });
    expect(insertTemplate('  \n ', 'Entry', 2, 2).content).toBe('Entry');
  });

  it('inserts after the cursor on lines of its own, and never removes what was typed', () => {
    const typed = 'Arrived at 0412.';
    expect(insertTemplate(typed, 'Entry:', typed.length, typed.length).content).toBe('Arrived at 0412.\n\nEntry:');
    const middle = insertTemplate('AB', 'X', 1, 1);
    expect(middle.content).toBe('A\n\nX\n\nB');
    expect(middle.caret).toBe(4);
  });

  it('keeps a selection, inserting after it', () => {
    expect(insertTemplate('keep this', 'T', 0, 4).content).toBe('keep\n\nT\n\n this');
  });

  it('adds no blank lines where the cursor is already at a line start or end', () => {
    expect(insertTemplate('line\n', 'T', 5, 5).content).toBe('line\nT');
    expect(insertTemplate('a\nb', 'T', 2, 2).content).toBe('a\nT\n\nb');
  });

  it('puts the template at the end when the cursor is outside the text', () => {
    expect(insertTemplate('abc', 'T', 99, 99).content).toBe('abc\n\nT');
  });
});

describe('templateLabel', () => {
  it('says whose a template is, unless it is the agency’s', () => {
    const label = (from: 'Agency' | 'Role' | 'Region' | 'User', roleName: string | null = null) =>
      templateLabel({ name: 'Burglary', from, roleName });
    expect(label('Agency')).toBe('Burglary');
    expect(label('User')).toBe('Burglary (my own)');
    expect(label('Role', 'Patrol officer')).toBe('Burglary (Patrol officer)');
    expect(label('Role')).toBe('Burglary (my role)');
    expect(label('Region')).toBe('Burglary (from the region)');
  });
});
