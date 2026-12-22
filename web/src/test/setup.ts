import '@testing-library/jest-dom/vitest';
import { installResizeObserverStub } from './resizeObserver';

// jsdom has no ResizeObserver; DataTable measures its own width with one (roadmap 1.23 D16).
installResizeObserverStub();

// React Aria waits 100 ms before its first announcement. A file that ends sooner takes `document` away under it, which fails the whole run
// on a slow machine; it says nothing once its region is gone.
afterAll(() => {
  document.querySelectorAll('[data-live-announcer]').forEach((region) => region.remove());
});
