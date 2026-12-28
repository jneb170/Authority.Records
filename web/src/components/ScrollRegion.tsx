// A table that needs two dimensions (a report's figures by row and column) scrolls sideways inside a named region
// (roadmap 1.23 D17). The region takes the focus, so a keyboard can scroll it, and is labelled, so a screen reader
// names what it holds. The layout checks' R1 leaves what is inside one out (`data-layout-scroll`). A list of records
// is never put in one: it is a DataTable, which fits its own width (D16).
import type { ReactNode } from 'react';
import styles from './ScrollRegion.module.css';

export interface ScrollRegionProps {
  /** Names the region for assistive technology: what the table in it shows. */
  label: string;
  children: ReactNode;
  className?: string;
}

export function ScrollRegion({ label, children, className }: ScrollRegionProps) {
  return (
    <div
      className={[styles.region, className ?? ''].join(' ').trim()}
      role="region"
      aria-label={label}
      // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrollable region must be focusable (WCAG 2.1.1)
      tabIndex={0}
      data-layout-scroll=""
    >
      {children}
    </div>
  );
}
