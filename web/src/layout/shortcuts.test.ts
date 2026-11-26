import { leftToControl, matchesBinding } from './shortcuts';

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

describe('leftToControl', () => {
  const inside = (html: string, selector: string) => {
    document.body.innerHTML = html;
    return document.querySelector(selector);
  };

  it('leaves Escape to a combobox, so a picker never releases the lock', () => {
    const input = inside('<input role="combobox" />', 'input');
    expect(leftToControl({ key: 'Escape', target: input })).toBe(true);
  });

  it('lets the other hotkeys through from a combobox, so Save works from a picker', () => {
    const input = inside('<input role="combobox" />', 'input');
    expect(leftToControl({ key: 's', target: input })).toBe(false);
  });

  it('leaves every key to a dialog', () => {
    const button = inside('<div role="dialog"><button>OK</button></div>', 'button');
    expect(leftToControl({ key: 's', target: button })).toBe(true);
  });

  it('takes Escape from an ordinary field', () => {
    const input = inside('<input />', 'input');
    expect(leftToControl({ key: 'Escape', target: input })).toBe(false);
  });
});
