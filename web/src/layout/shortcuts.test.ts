import { matchesBinding } from './shortcuts';

const key = (k: string, mods: Partial<Record<'altKey' | 'ctrlKey' | 'shiftKey' | 'metaKey', boolean>> = {}) => ({
  key: k,
  altKey: false,
  ctrlKey: false,
  shiftKey: false,
  metaKey: false,
  ...mods,
});

describe('matchesBinding', () => {
  it.each([
    ['Alt+N', key('n', { altKey: true }), true],
    ['Alt+N', key('n'), false],
    ['Alt+N', key('n', { altKey: true, shiftKey: true }), false],
    ['F2', key('F2'), true],
    ['Escape', key('Escape'), true],
    ['Esc', key('Escape'), true],
    ['Ctrl+Shift+S', key('S', { ctrlKey: true, shiftKey: true }), true],
    ['Alt+S', key('s', { altKey: true, metaKey: true }), false],
  ])('%s', (binding, event, expected) => {
    expect(matchesBinding(event, binding)).toBe(expected);
  });
});
