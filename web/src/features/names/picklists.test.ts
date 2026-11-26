import { describe, expect, it } from 'vitest';
import { labelFor, unlistedLabel, unreadLabel, type PicklistRead } from './picklists';

const item = { id: 'f', label: 'Female' } as PicklistRead['items'] extends (infer T)[] | undefined ? T : never;
const read = (change: Partial<PicklistRead>): PicklistRead => ({
  items: [item],
  isError: false,
  isPending: false,
  ...change,
});

describe('labelFor', () => {
  it('shows the label of a listed value and nothing for no value', () => {
    expect(labelFor(read({}), 'f')).toBe('Female');
    expect(labelFor(read({}), null)).toBeUndefined();
  });

  it("says a value is not in the agency's list rather than hiding it", () => {
    expect(labelFor(read({}), 'other-agency')).toBe(unlistedLabel);
  });

  it('says the list could not be read, not that the value is missing from it', () => {
    expect(labelFor(read({ items: undefined, isError: true }), 'f')).toBe(unreadLabel);
  });

  it('waits while the list loads', () => {
    expect(labelFor(read({ items: undefined, isPending: true }), 'f')).toBe('…');
  });
});
