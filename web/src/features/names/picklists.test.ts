import { describe, expect, it } from 'vitest';
import { labelFor, unlistedLabel, unreadLabel, type PicklistRead } from './picklists';

const read = (change: Partial<PicklistRead>): PicklistRead => ({
  labels: { f: 'Female', old: 'Retired label' },
  isError: false,
  isPending: false,
  ...change,
});

describe('labelFor', () => {
  it('shows the label of a stored value, a retired or another agency item included, and nothing for no value', () => {
    expect(labelFor(read({}), 'f')).toBe('Female');
    expect(labelFor(read({}), 'old')).toBe('Retired label');
    expect(labelFor(read({}), null)).toBeUndefined();
  });

  it('says a value is unknown rather than hiding it', () => {
    expect(labelFor(read({}), 'gone')).toBe(unlistedLabel);
  });

  it('says the labels could not be read, not that the value is unknown', () => {
    expect(labelFor(read({ labels: undefined, isError: true }), 'f')).toBe(unreadLabel);
  });

  it('waits while the labels load', () => {
    expect(labelFor(read({ labels: undefined, isPending: true }), 'f')).toBe('…');
  });
});
