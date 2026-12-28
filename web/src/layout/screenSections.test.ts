import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { goToSection } from './screenSections';

/** jsdom lays nothing out: `resize` stands for the page's height changing. */
let resize: (() => void) | undefined;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'requestAnimationFrame'] });
  vi.stubGlobal(
    'ResizeObserver',
    class {
      constructor(private readonly changed: () => void) {}
      observe() {
        resize = this.changed;
      }
      disconnect() {
        if (resize === this.changed) resize = undefined;
      }
    },
  );
  document.body.innerHTML = '<h2 id="sec-a" tabindex="-1">A</h2><button>Elsewhere</button>';
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  document.body.innerHTML = '';
});

/** Goes to the section and returns its heading's scrolls. */
function go() {
  const scrolled = vi.fn();
  (document.getElementById('sec-a') as HTMLElement).scrollIntoView = scrolled;
  goToSection('sec-a');
  vi.advanceTimersByTime(100);
  expect(scrolled).toHaveBeenCalledTimes(1);
  return scrolled;
}

describe('goToSection', () => {
  it('keeps the section in place while the page changes height', () => {
    const scrolled = go();
    resize?.();
    resize?.();
    expect(scrolled).toHaveBeenCalledTimes(3);
  });

  it.each(['keydown', 'pointerdown', 'click', 'wheel', 'touchstart'])('lets go on %s', (type) => {
    const scrolled = go();
    resize?.();
    window.dispatchEvent(new Event(type));
    resize?.();
    expect(scrolled).toHaveBeenCalledTimes(2);
  });

  it('lets go when the focus has moved, and after ten seconds', () => {
    let scrolled = go();
    resize?.();
    expect(scrolled).toHaveBeenCalledTimes(2);
    document.querySelector<HTMLButtonElement>('button')?.focus();
    resize?.();
    expect(scrolled).toHaveBeenCalledTimes(2);

    scrolled = go();
    vi.advanceTimersByTime(10_000);
    resize?.();
    expect(scrolled).toHaveBeenCalledTimes(1);
  });
});
