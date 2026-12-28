import { describe, expect, it } from 'vitest';
import { helpTasks } from './guides';
import { searchHelp } from './searchHelp';

const found = (typed: string) => searchHelp(helpTasks, typed).map((task) => task.address);

describe('searchHelp', () => {
  it('finds nothing for nothing typed', () => {
    expect(found('')).toEqual([]);
    expect(found('  ')).toEqual([]);
  });

  it('puts a task whose title holds the words first', () => {
    expect(found('citation')[0]).toBe('officer-write-a-citation');
    expect(found('Narrative')[0]).toBe('officer-write-the-narrative');
  });

  it('finds a task by another word for it, and by a word in its steps', () => {
    expect(found('ticket')).toContain('officer-write-a-citation');
    expect(found('locked out')).toContain('administrator-help-someone-sign-in');
    expect(found('VIN')).toContain('officer-find-a-record');
    expect(found('Withdraw submission')).toEqual(['officer-submit-for-review']);
  });

  it('asks for every word typed', () => {
    expect(found('citation zebra')).toEqual([]);
  });
});
