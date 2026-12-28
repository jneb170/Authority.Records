// One part of a record's form, in the place where the record says it (roadmap 4.13, D6): read, it is its heading and its
// text; while the record is edited it has one button, "Change", which puts its fields there instead, and a click or tap
// anywhere on it does the same, going to the field of the value clicked (`data-edit` names it: a field's id, or the
// `data-field` of what holds it). The screen has one
// form and one Save: opening a part changes what is drawn, never what is sent (`useFormParts` says which are open). What
// holds something not saved, or an error, offers no Close and says so.
import {
  useCallback,
  useEffect,
  useEffectEvent,
  useId,
  useLayoutEffect,
  useRef,
  type FormEvent,
  type MouseEvent,
  type PointerEvent,
  type ReactNode,
} from 'react';
import { flushSync } from 'react-dom';
import { ChevronUp, Pencil } from 'lucide-react';
import { declareFolded } from '../layout/screenSections';
import { Button } from './Button';
import { firstEditableIn, focusIfLost, focusWhenPresent } from './focusAfterDialog';
import type { OpenPart } from './useFormParts';
import styles from './FormPart.module.css';

export interface FormPartProps {
  /** The id of the part's heading, which names it: links, the Sections menu and the tests find the part by it. */
  headingId: string;
  title: string;
  /** 2, a card of its own; 3, a part of another card. */
  level?: 2 | 3;
  /** The part's element: the screen's card, or its place in one. */
  className?: string | undefined;
  part: OpenPart;
  /** False where this user may not change it though the record is being edited: it says why itself, in `text`. */
  canChange?: boolean;
  /** Ids inside `text` that a link may name: going to one opens the part, as going to its heading does. */
  anchors?: readonly string[];
  /** What the record says, while the part is closed. */
  text: ReactNode;
  /** Drawn below in both looks: what must be said or done without opening the part. */
  always?: ReactNode;
  /** Enter in one of its fields: the screen's one Save. */
  onSubmit: (event: FormEvent<HTMLFormElement>) => void;
  /** The fields, built only while they are on the page. */
  children: () => ReactNode;
}

const noAnchors: readonly string[] = [];
const hasFocus = () => document.activeElement !== null && document.activeElement !== document.body;

/** What does something of its own when pressed. */
const controls = 'a, button, input, select, textarea, label, summary, [role="button"], [role="link"]';
/** A mouse's click waits this long for a second one: a double click selects a word to copy, and must open nothing. */
export const doubleClickWait = 250;
/** Held this long it is a press to select text, not a tap, whatever click a browser sends after it. */
export const longPress = 500;

/** Somebody has selected text in `element`, to copy it. */
function selectedIn(element: Element): boolean {
  const selection = window.getSelection();
  if (!selection || selection.isCollapsed) return false;
  return element.contains(selection.anchorNode) || element.contains(selection.focusNode);
}

export function FormPart({
  headingId,
  title,
  level = 2,
  className,
  part,
  canChange = true,
  anchors = noAnchors,
  text,
  always,
  onSubmit,
  children,
}: FormPartProps) {
  const bodyId = useId();
  const body = useRef<HTMLFormElement>(null);
  const { shown, unsaved, editing, canClose } = part;
  const offers = editing && canChange;
  const opens = offers && !shown;

  // Whatever goes to the part (the Sections menu, Ctrl+K, a readiness link) opens it on the way.
  const open = useEffectEvent(() => part.open());
  const ids = [headingId, ...anchors].join(' ');
  useEffect(() => {
    if (!opens) return;
    const undo = ids.split(' ').map((id) => declareFolded(id, () => open()));
    return () => undo.forEach((forget) => forget());
  }, [opens, ids]);

  // The edit ended (Save or Release by its shortcut, a lapsed lock) and took the field or the button somebody was on off
  // the page: the focus goes to the part's heading, not to nowhere. A focused element that is taken off the page tells
  // React of no blur, so `inside` still says where the focus was.
  const inside = useRef(false);
  const section = useRef<HTMLElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  useLayoutEffect(() => {
    if (inside.current && !hasFocus()) heading.current?.focus();
  }, [shown, editing, canClose]);
  // The part itself went: it is empty now and stands on the "Not on this report" card, under the same id. Not when the
  // whole page did (its column with it): the next page has a focus of its own.
  useLayoutEffect(
    () => () => {
      const place = section.current?.parentElement;
      if (inside.current)
        focusIfLost(() =>
          place?.isConnected
            ? (document.getElementById(headingId) ?? document.querySelector<HTMLElement>('[data-page-heading]'))
            : null,
        );
    },
    [headingId],
  );

  // The field of the value named, or the part's first where none was, or it takes no input (the incident number).
  const fieldOf = (name: string | undefined) => {
    const form = body.current;
    if (!form) return null;
    const holder = name ? (document.getElementById(name) ?? form.querySelector(`[data-field="${name}"]`)) : null;
    if (holder && form.contains(holder)) {
      if (holder.matches('input:not([readonly]), textarea:not([readonly])')) return holder as HTMLElement;
      const inside = firstEditableIn(holder);
      if (inside) return inside;
    }
    return firstEditableIn(form);
  };

  // Drawn and focused at once, not a frame later: a phone raises its keyboard only for a focus made by the tap itself.
  const openAt = (name: string | undefined) => {
    flushSync(() => part.open());
    const field = fieldOf(name);
    if (!field) {
      focusWhenPresent(() => fieldOf(name));
      return;
    }
    field.focus();
    // A time is retyped whole, not corrected a character at a time.
    if (name?.endsWith('-time') && field instanceof HTMLInputElement) field.select();
  };

  const waiting = useRef<number>(undefined);
  // The next press anywhere ends the wait: the second click of a double click, or work gone on to somewhere else.
  const stopWaiting = useCallback(function stop() {
    window.clearTimeout(waiting.current);
    document.removeEventListener('pointerdown', stop, true);
  }, []);
  // Nothing opens after the part stopped offering it (Save, Release, a lapse), or left the page.
  useEffect(() => stopWaiting, [opens, stopWaiting]);
  // Some browsers' click does not say what made it, so the press that began it is asked.
  const pressed = useRef<{ at: number; by: string }>(undefined);
  const press = (event: PointerEvent) => {
    pressed.current = { at: event.timeStamp, by: event.pointerType };
  };

  const openFromClick = (event: MouseEvent<HTMLElement>) => {
    const at = event.target as Element;
    const whole = event.currentTarget;
    stopWaiting();
    const press = pressed.current;
    pressed.current = undefined;
    const held = press !== undefined && event.timeStamp - press.at >= longPress;
    // A dialog drawn from inside the part passes its clicks here though it is not on it.
    if (held || event.defaultPrevented || !whole.contains(at) || at.closest(controls) || selectedIn(whole)) return;
    const name = at.closest<HTMLElement>('[data-edit]')?.dataset.edit;
    const by = press?.by || (event.nativeEvent as Partial<globalThis.PointerEvent>).pointerType;
    if (by !== 'mouse') openAt(name);
    else if (event.detail < 2) {
      waiting.current = window.setTimeout(() => {
        stopWaiting();
        if (!selectedIn(whole)) openAt(name);
      }, doubleClickWait);
      document.addEventListener('pointerdown', stopWaiting, true);
    }
  };

  const Heading = level === 2 ? 'h2' : 'h3';
  return (
    // It notes whether the focus is in it, and a click on it is a shortcut for its button: the keyboard and a screen
    // reader have the button.
    // eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions, jsx-a11y/click-events-have-key-events
    <section
      ref={section}
      className={[className, opens && styles.opens].filter(Boolean).join(' ')}
      onClick={opens ? openFromClick : undefined}
      onPointerDown={press}
      aria-labelledby={headingId}
      onFocus={() => (inside.current = true)}
      onBlur={() => (inside.current = false)}
    >
      <div className={styles.head}>
        <Heading ref={heading} id={headingId} tabIndex={-1} className={level === 2 ? styles.title : styles.sideTitle}>
          {title}
        </Heading>
        {shown && unsaved && <span className={styles.unsaved}>Not saved</span>}
        {offers && (!shown || canClose) && (
          <Button
            variant="quiet"
            className={styles.toggle ?? ''}
            aria-expanded={shown}
            aria-controls={shown ? bodyId : undefined}
            aria-label={`${shown ? 'Close' : 'Change'} ${title}`}
            onPress={() => {
              if (shown) part.close();
              else {
                part.open();
                focusWhenPresent(() => body.current && firstEditableIn(body.current));
              }
            }}
          >
            {shown ? <ChevronUp aria-hidden="true" /> : <Pencil aria-hidden="true" />}
            {shown ? 'Close' : 'Change'}
          </Button>
        )}
      </div>
      {shown ? (
        // Not named, so not a landmark: the section around it is.
        <form id={bodyId} ref={body} noValidate onSubmit={onSubmit}>
          {children()}
          {/* What makes Enter in a field submit; Save itself is in the bar. */}
          <button type="submit" hidden tabIndex={-1} aria-hidden="true" />
        </form>
      ) : (
        text
      )}
      {always}
    </section>
  );
}
