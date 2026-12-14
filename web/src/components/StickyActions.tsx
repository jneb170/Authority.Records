import { useContext, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { ActionSlot } from '../layout/actionSlot';

/**
 * Renders its children in the frame's action slot, the bar stuck to the bottom of the screen after the form (roadmap
 * 1.23 D14), so Save, Release and the lock's notices are in reach at any scroll position and come after the last field
 * in the tab order. Renders in place where there is no slot: outside the frame, and inside a dialog (`InPlaceActions`).
 * The buttons inside work as they would in place: a submit button names its form by its `form` attribute.
 */
export function StickyActions({ children }: { children: ReactNode }) {
  const slot = useContext(ActionSlot);
  return slot ? createPortal(children, slot) : <>{children}</>;
}
