import '@testing-library/jest-dom/vitest';
import { installResizeObserverStub } from './resizeObserver';

// jsdom has no ResizeObserver; DataTable measures its own width with one (roadmap 1.23 D16).
installResizeObserverStub();
