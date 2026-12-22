import { queueKeyOf } from './keys';
import { changedText, waitedFor, waitedForSpoken } from './labels';
import { nextAfter, queueSearch } from './listSearch';

const press = (key: string, target: Element, change: Partial<KeyboardEventInit> = {}) => {
  let found: ReturnType<typeof queueKeyOf>;
  const listen = (e: Event) => (found = queueKeyOf(e as KeyboardEvent));
  document.body.append(target);
  target.addEventListener('keydown', listen);
  target.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, ...change }));
  target.remove();
  return found;
};
const element = (html: string) => {
  const box = document.createElement('div');
  box.innerHTML = html;
  return box.firstElementChild as Element;
};

describe('the queue’s keys', () => {
  it('act on a button, a link, a radio and the queue itself, in either case', () => {
    expect(press('j', element('<a href="#x">x</a>'))).toBe('next');
    expect(press('K', element('<div></div>'))).toBe('previous');
    expect(press('a', element('<input type="radio">'))).toBe('accept');
    expect(press('r', element('<button>x</button>'))).toBe('reject');
    expect(press('x', element('<button>x</button>'))).toBeUndefined();
  });

  it.each([
    '<input type="text">',
    '<input type="date">',
    '<textarea></textarea>',
    '<button aria-haspopup="listbox">x</button>',
    '<div role="dialog"></div>',
  ])('never act while %s has the focus', (html) => {
    expect(press('a', element(html))).toBeUndefined();
  });

  it('never act with a modifier, or again while held down', () => {
    for (const change of [{ ctrlKey: true }, { altKey: true }, { metaKey: true }, { shiftKey: true }, { repeat: true }])
      expect(press('a', element('<button>x</button>'), change)).toBeUndefined();
  });
});

describe('after an answer', () => {
  const ids = (...all: string[]) => all.map((id) => ({ id }));
  it('goes on to the next that still waits, then to the first, then to none', () => {
    expect(nextAfter(ids('a', 'b', 'c'), 'b', ids('a', 'c'))).toBe('c');
    // C was answered by someone else meanwhile, and D came in.
    expect(nextAfter(ids('a', 'b', 'c'), 'b', ids('a', 'd'))).toBe('a');
    expect(nextAfter(ids('a'), 'a', ids())).toBeUndefined();
    // A list not read again yet still holds it: never the same one twice.
    expect(nextAfter(ids('a'), 'a', ids('a'))).toBeUndefined();
  });
});

it('says how long one has waited, and how it is read out', () => {
  const now = Date.UTC(2026, 11, 22, 12);
  const ago = (minutes: number) => waitedFor(now - minutes * 60_000, now);
  expect([ago(0), ago(1), ago(59), ago(60), ago(23 * 60 + 59), ago(24 * 60), ago(72 * 60)]).toEqual([
    'under 1 min',
    '1 min',
    '59 min',
    '1 h',
    '23 h',
    '1 day',
    '3 days',
  ]);
  // The server's clock may be ahead of this one.
  expect(ago(-5)).toBe('under 1 min');
  expect(['12 min', '1 h', '2 days'].map(waitedForSpoken)).toEqual(['12 minutes', '1 hour', '2 days']);
});

it('names what a change is about, and leaves out a field it has no word for', () => {
  expect(changedText(['received-at', 'address', 'something-new'])).toBe('Time received, address');
});

it('takes nothing but codes and ids from the address', () => {
  expect(queueSearch.parse({ view: 'x', kind: 'y', page: 0, size: 7, item: 'z' })).toEqual({});
});
