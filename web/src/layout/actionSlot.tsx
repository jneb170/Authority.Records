import { createContext, type ReactNode } from 'react';
import { ModalOverlay as AriaModalOverlay, type ModalOverlayProps } from 'react-aria-components';

/**
 * The frame's action slot (roadmap 1.23 D14): the last child of `main`, stuck to the bottom of the viewport, which
 * `StickyActions` renders into. Null where there is no frame (a component test) and inside a dialog, so a form in a
 * dialog keeps its buttons in the dialog rather than sending them to the inert page behind it (React context crosses
 * a portal, so a dialog opened from a screen would otherwise see the screen's slot).
 */
export const ActionSlot = createContext<HTMLElement | null>(null);

/** The start of the same bar, before the actions, which `SectionNav` renders its button into (D18). Null as above. */
export const SectionSlot = createContext<HTMLElement | null>(null);

/** A line of its own at the start of the same bar, before the rest: what a phone's Recent sheet put in the form. Null outside the frame. */
export const NoticeSlot = createContext<HTMLElement | null>(null);

/** A line of its own at the end of the same bar, after the actions: the demo's guided tour (features/tour). Null outside the frame. */
export const GuideSlot = createContext<HTMLElement | null>(null);

/** Puts null slots around what it holds: what `StickyActions` and `SectionNav` hold there renders in place. */
export function InPlaceActions({ children }: { children: ReactNode }) {
  return (
    <SectionSlot.Provider value={null}>
      <ActionSlot.Provider value={null}>{children}</ActionSlot.Provider>
    </SectionSlot.Provider>
  );
}

/**
 * React Aria's `ModalOverlay` with a null action slot inside it. Every modal in the app imports this one, not React
 * Aria's (a test in `theme/layoutRules.test.ts` holds every file to it), so no dialog sends its buttons to the page behind.
 */
export function ModalOverlay(props: ModalOverlayProps) {
  return (
    <InPlaceActions>
      <AriaModalOverlay {...props} />
    </InPlaceActions>
  );
}
