// jsdom lays nothing out and has no ResizeObserver. This stub records what each observer watches, so a test can
// give an element a width and have its observers told, as a browser would after a layout (roadmap 1.23 PR 5).
import { act } from '@testing-library/react';

type Watcher = { observer: StubResizeObserver; callback: ResizeObserverCallback };

const watchers = new Map<Element, Set<Watcher>>();

class StubResizeObserver implements ResizeObserver {
  private readonly callback: ResizeObserverCallback;
  private readonly watched = new Set<Element>();

  constructor(callback: ResizeObserverCallback) {
    this.callback = callback;
  }

  observe(target: Element) {
    this.watched.add(target);
    const set = watchers.get(target) ?? new Set<Watcher>();
    set.add({ observer: this, callback: this.callback });
    watchers.set(target, set);
  }

  unobserve(target: Element) {
    this.watched.delete(target);
    const set = watchers.get(target);
    if (!set) return;
    for (const w of set) if (w.observer === this) set.delete(w);
  }

  disconnect() {
    for (const target of [...this.watched]) this.unobserve(target);
  }
}

export function installResizeObserverStub() {
  globalThis.ResizeObserver = StubResizeObserver;
}

/** Gives `el` a content width in px and tells the observers watching it. */
export function resizeTo(el: Element, width: number, height = 100) {
  Object.defineProperty(el, 'clientWidth', { configurable: true, value: width });
  const contentRect = { x: 0, y: 0, top: 0, left: 0, width, height, right: width, bottom: height } as DOMRectReadOnly;
  const entry = { target: el, contentRect, borderBoxSize: [], contentBoxSize: [], devicePixelContentBoxSize: [] };
  act(() => {
    for (const w of watchers.get(el) ?? []) w.callback([entry as unknown as ResizeObserverEntry], w.observer);
  });
}

/** How many observers watch `el` (a test checks an unmounted list stops watching). */
export function observerCount(el: Element) {
  return watchers.get(el)?.size ?? 0;
}
