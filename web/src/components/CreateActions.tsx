import type { ReactNode } from 'react';
import { StickyActions } from './StickyActions';
import styles from './CreateActions.module.css';

/**
 * The buttons of a form that makes a record (Create, Cancel), in the bar stuck to the bottom of the screen (roadmap 1.23
 * D14, PR 8), so a form taller than the screen can be sent from anywhere in it. The submit button names its form by its
 * `form` attribute, since the bar is outside it.
 */
export function CreateActions({ label, children }: { label: string; children: ReactNode }) {
  return (
    <StickyActions>
      <div role="group" aria-label={label} className={styles.bar}>
        {children}
      </div>
    </StickyActions>
  );
}
