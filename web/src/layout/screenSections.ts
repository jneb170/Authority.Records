// The sections of the screen that is open (roadmap 1.23 D18): what `SectionNav` was given, read by its menu and by the
// command palette, which sits in the header, outside the screen. A screen declares every section it can show; what is
// offered is read from the page when a menu opens, so a section the user's role or the record leaves out is not
// offered, and the order is the page's own, whatever order they were declared in.
import { claimFocus } from './focusHeading';
import { flushSync } from 'react-dom';
import { afterDialog } from '../components/focusAfterDialog';

export interface ScreenSection {
  /** The id of the section's heading, which takes the focus: give it `tabIndex={-1}`. */
  id: string;
  /** The heading's words, as the menu and the palette show them. */
  label: string;
  /** How many of its fields are in error (`withErrors`). */
  errors?: number;
}

/** A section with the form's fields it holds, for `withErrors`. */
export interface FormSection<Field extends string> {
  id: string;
  label: string;
  fields?: readonly Field[];
}

/** The sections, each with how many of its fields the form has an error on (React Hook Form's `formState.errors`). */
export function withErrors<Field extends string>(
  sections: readonly FormSection<Field>[],
  errors: Partial<Record<Field, { message?: unknown } | undefined>>,
): ScreenSection[] {
  return sections.map(({ id, label, fields = [] }) => ({
    id,
    label,
    errors: fields.filter((f) => errors[f]?.message).length,
  }));
}

let declared: readonly ScreenSection[] = [];

/** Makes these the open screen's sections, until the function it returns is called or others are declared. */
export function declareSections(sections: readonly ScreenSection[]): () => void {
  declared = sections;
  return () => {
    if (declared === sections) declared = [];
  };
}

/** The declared sections whose heading is on the page now, in the page's order. */
export function sectionsOnScreen(): ScreenSection[] {
  return declared
    .flatMap((section) => {
      const heading = document.getElementById(section.id);
      return heading ? [{ section, heading }] : [];
    })
    .sort((a, b) => (a.heading.compareDocumentPosition(b.heading) & Node.DOCUMENT_POSITION_FOLLOWING ? -1 : 1))
    .map(({ section }) => section);
}

/** The parts folded into a card of their names (components/EmptyParts.tsx), by heading id: what opens each. */
const folded = new Map<string, () => void>();

/** Says that the section `id` is folded, until the function it returns is called. */
export function declareFolded(id: string, open: () => void): () => void {
  folded.set(id, open);
  return () => {
    if (folded.get(id) === open) folded.delete(id);
  };
}

/** Opens the section `id` if it is folded, with the page changed by the time this returns. Never call it while rendering. */
export function openFolded(id: string) {
  const open = folded.get(id);
  if (open) flushSync(open);
}

/** The section last gone to and where the page then stood: near the page's end its heading cannot reach the top. */
let wentTo: { id: string; scrollY: number } | undefined;

/**
 * The id of the section in view: the one gone to while the page has not been scrolled since, else the last whose
 * heading has passed the top quarter of the screen. Undefined above the first.
 */
export function sectionInView(sections: readonly ScreenSection[]): string | undefined {
  if (wentTo && wentTo.scrollY === window.scrollY && sections.some((s) => s.id === wentTo?.id)) return wentTo.id;
  let current: { id: string; top: number } | undefined;
  for (const { id } of sections) {
    const top = document.getElementById(id)?.getBoundingClientRect().top;
    // The lowest such heading, not the last in the document: a side column's stands beside the first section's.
    if (top !== undefined && top <= window.innerHeight / 4 && (!current || top > current.top)) current = { id, top };
  }
  return current?.id;
}

/** How long a section gone to is held in its place at most, for a page that is slow to load or never stops changing. */
const holdForMs = 10_000;
const takeOver = ['keydown', 'pointerdown', 'click', 'wheel', 'touchstart'] as const;
let release: (() => void) | undefined;

/**
 * Scrolls `card` to the top, and again each time the page's height changes: the parts above may still be loading, and
 * would leave the heading under the header or far down the screen. Lets go when the person types, clicks or scrolls, when
 * the focus leaves the heading, or after `holdForMs`.
 */
function holdInPlace(id: string, heading: HTMLElement, card: Element) {
  release?.();
  const scroll = () => {
    card.scrollIntoView?.({ block: 'start' });
    wentTo = { id, scrollY: window.scrollY };
  };
  scroll();
  if (typeof ResizeObserver === 'undefined') return;
  const observer = new ResizeObserver(() => {
    if (document.activeElement === heading) scroll();
    else letGo();
  });
  const timer = window.setTimeout(() => letGo(), holdForMs);
  const letGo = () => {
    observer.disconnect();
    window.clearTimeout(timer);
    for (const type of takeOver) window.removeEventListener(type, letGo, true);
  };
  for (const type of takeOver) window.addEventListener(type, letGo, true);
  // The columns around it too: in a grid, the body keeps its height while the taller column is another one.
  for (let around = card.parentElement; around; around = around.parentElement) observer.observe(around);
  release = letGo;
}

/**
 * Scrolls to a section and focuses its heading, once the menu or palette it was chosen in has closed and given the
 * focus back. The page's scroll padding keeps it clear of the header. A folded section opens first.
 */
export function goToSection(id: string) {
  afterDialog(() => {
    openFolded(id);
    const heading = document.getElementById(id);
    if (!heading) return;
    claimFocus(heading);
    // The whole card, with its edge, where the heading names one.
    holdInPlace(id, heading, heading.closest(`[aria-labelledby~="${id}"]`) ?? heading);
  });
}
