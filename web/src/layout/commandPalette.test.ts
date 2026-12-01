import { describe, expect, it } from 'vitest';
import { Permissions } from '../auth/permissions';
import { visibleNavigation } from './navigation';
import { isPaletteKey, paletteHint, paletteItems } from './commandPalette';

const all = visibleNavigation(Object.values(Permissions), false);
const some = visibleNavigation([Permissions.recordsRead, Permissions.incidentRead], false);

describe('paletteItems', () => {
  it('offers only screens of the navigation, filtered by the typed text', () => {
    const labels = paletteItems(some, '').map((i) => i.label);
    expect(labels).toEqual(['Home', 'Incidents']);
    expect(paletteItems(all, 'arrest').map((i) => i.to)).toEqual(['/arrests']);
    expect(paletteItems(some, 'arrest')).toEqual([]);
  });
  it('offers classic-view screens never (they have no route here)', () => {
    expect(paletteItems(all, '').every((i) => i.to.startsWith('/'))).toBe(true);
    expect(paletteItems(all, 'Roles')).toEqual([]);
  });
  it('turns a record number into by-number routes for the types the user may read', () => {
    expect(paletteItems(all, '12345').map((i) => i.to)).toEqual([
      '/incidents/by-number/12345',
      '/arrests/by-number/12345',
      '/citations/by-number/12345',
      '/protection-orders/by-number/12345',
      '/warrants/by-number/12345',
    ]);
    expect(paletteItems(some, ' 007 ').map((i) => i.to)).toEqual(['/incidents/by-number/7']);
  });
  it('does not treat a number too long to be exact as a record number', () => {
    expect(paletteItems(all, '1234567890123456')).toEqual([]);
  });
});

describe('isPaletteKey', () => {
  const e = (o: object) => ({ key: 'k', ctrlKey: false, metaKey: false, altKey: false, shiftKey: false, ...o });
  it('is Ctrl+K, or Cmd+K on a Mac, and nothing else', () => {
    expect(isPaletteKey(e({ ctrlKey: true }), false)).toBe(true);
    expect(isPaletteKey(e({ metaKey: true, key: 'K' }), false)).toBe(false);
    expect(isPaletteKey(e({ metaKey: true, key: 'K' }), true)).toBe(true);
    expect(isPaletteKey(e({ ctrlKey: true }), true)).toBe(false);
    expect(isPaletteKey(e({}), false)).toBe(false);
    expect(isPaletteKey(e({ ctrlKey: true, shiftKey: true }), false)).toBe(false);
    expect(isPaletteKey(e({ ctrlKey: true, key: 'j' }), false)).toBe(false);
  });
});

it('shows the key as the platform has it', () => {
  expect(paletteHint(true)).toBe('⌘ K');
  expect(paletteHint(false)).toBe('Ctrl K');
});
