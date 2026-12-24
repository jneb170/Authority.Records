// The command palette (roadmap 2.5): Ctrl+K, or Cmd+K on a Mac, opens a modal with a combobox. Type to filter the screens
// the navigation offers, or type a record number to open a record of a type with a by-number route (`byNumberTypes`)
// (the by-number routes; no endpoint of its own), or search all records for what is typed (roadmap 1.14: the search
// screen, with the term in the history entry's state and its request to run), or go to a section of the record that is
// open, under "On this screen" (roadmap 1.23 D18). Arrow keys move through the list, Enter
// opens, Escape closes.
import { useEffect, useId, useRef, useState } from 'react';
import { useNavigate } from '@tanstack/react-router';
import { Search } from 'lucide-react';
import { Dialog, Heading, Input, Label, Modal, TextField } from 'react-aria-components';
import { ModalOverlay } from './actionSlot';
import { useAgencySettings } from '../api/agency';
import { Button } from '../components/Button';
import { typedSearchState } from '../components/typedSearch';
import { isMac, isPaletteKey, paletteHint, paletteItems, searchAll, type PaletteItem } from './paletteItems';
import { goToSection, sectionsOnScreen } from './screenSections';
import { leftToControl, matchesBinding } from './shortcuts';
import type { NavSection } from './navigation';
import styles from './CommandPalette.module.css';

/** `inAgency`: whether the session works in an agency, whose hotkeys the palette leaves alone; in none it reads none. */
export function CommandPalette({ sections, inAgency }: { sections: readonly NavSection[]; inAgency: boolean }) {
  const [open, setOpen] = useState(false);
  const { data: settings } = useAgencySettings({ enabled: inAgency });
  const hotkeys = settings?.hotkeys;
  const hint = paletteHint(isMac());

  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.defaultPrevented || event.repeat || event.isComposing || event.keyCode === 229) return;
      if (!isPaletteKey(event)) return;
      // Another dialog or picker has the focus: leave the key to it (the palette's own dialog may close itself).
      if (leftToControl(event) && !(event.target instanceof Element && event.target.closest('[data-palette]'))) return;
      // The agency's own hotkeys win: Ctrl+K stays theirs if they bound it.
      if (hotkeys && Object.values(hotkeys).some((b) => matchesBinding(event, b))) return;
      event.preventDefault();
      setOpen((o) => !o);
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [hotkeys]);

  return (
    <>
      <Button variant="quiet" onPress={() => setOpen(true)} aria-keyshortcuts="Control+K Meta+K">
        <Search aria-hidden="true" />
        <span className={styles.triggerText}>Go to…</span>
        <kbd className={styles.kbd}>{hint}</kbd>
      </Button>
      <ModalOverlay isOpen={open} onOpenChange={setOpen} isDismissable className={styles.overlay}>
        <Modal className={styles.modal}>
          <Dialog className={styles.dialog} data-palette aria-label="Go to">
            <PaletteBody sections={sections} onClose={() => setOpen(false)} hint={hint} />
          </Dialog>
        </Modal>
      </ModalOverlay>
    </>
  );
}

function PaletteBody({
  sections,
  onClose,
  hint,
}: {
  sections: readonly NavSection[];
  onClose: () => void;
  hint: string;
}) {
  const [text, setText] = useState('');
  const [active, setActive] = useState(0);
  const navigate = useNavigate();
  const listId = useId();
  // The open screen's sections as they are now: the palette covers it, so they stay.
  const [onThisScreen] = useState(sectionsOnScreen);
  const items = paletteItems(sections, text, onThisScreen);
  const firstSection = items.findIndex((i) => i.kind === 'section');
  const afterSections = items.findLastIndex((i) => i.kind === 'section') + 1;
  const current = Math.min(active, items.length - 1);
  const optionId = (i: number) => `${listId}-${i}`;
  const listRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    listRef.current?.querySelectorAll('[role="option"]')[current]?.scrollIntoView?.({ block: 'nearest' });
  }, [current]);

  const go = (i: number) => {
    const item = items[i];
    if (!item) return;
    onClose();
    if (item.kind === 'section') goToSection(item.sectionId);
    else if (item.term !== undefined)
      // The term in the entry's state, never the URL (#342); `run` asks the search screen to send it (A7).
      void navigate({
        to: item.to,
        search: {},
        state: typedSearchState(searchAll.list, { term: item.term, run: 1 }),
      });
    else void navigate({ to: item.to });
  };

  const onKeyDown = (event: React.KeyboardEvent) => {
    // A key that belongs to an input method's composition (the Enter that commits it, an arrow in its candidates).
    if (event.nativeEvent.isComposing || event.keyCode === 229) return;
    if (event.key === 'ArrowDown' && items.length) setActive((current + 1) % items.length);
    else if (event.key === 'ArrowUp' && items.length) setActive((current - 1 + items.length) % items.length);
    else if (event.key === 'Enter') go(current);
    else return;
    event.preventDefault();
  };

  const option = (item: PaletteItem, i: number) => (
    // The input keeps focus (aria-activedescendant), as the combobox pattern has it; Enter opens.
    // eslint-disable-next-line jsx-a11y/click-events-have-key-events, jsx-a11y/interactive-supports-focus
    <div
      key={item.key}
      id={optionId(i)}
      role="option"
      aria-selected={i === current}
      data-active={i === current || undefined}
      className={styles.option}
      onClick={() => go(i)}
      onMouseMove={() => setActive(i)}
    >
      {item.label}
      {item.kind === 'record' && <span className={styles.note}>by number</span>}
    </div>
  );

  return (
    <>
      <Heading slot="title" className="sr-only">
        Go to
      </Heading>
      <TextField
        className={styles.field}
        value={text}
        onChange={(v) => {
          setText(v);
          setActive(0);
        }}
        aria-label="Go to a screen, or type a record number"
      >
        <Label className="sr-only">Go to a screen, or type a record number</Label>
        {/* Initial focus inside a modal dialog is the dialog pattern (WAI-ARIA APG), not a page-load jump. */}
        <Input
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          role="combobox"
          aria-expanded={items.length > 0}
          aria-controls={listId}
          aria-autocomplete="list"
          aria-activedescendant={items.length ? optionId(current) : undefined}
          placeholder="Screen name or record number"
          className={styles.input}
          onKeyDown={onKeyDown}
        />
      </TextField>
      <div id={listId} ref={listRef} role="listbox" aria-label="Choices" className={styles.list}>
        {firstSection < 0 ? (
          items.map(option)
        ) : (
          <>
            {items.slice(0, firstSection).map(option)}
            <div role="group" aria-labelledby={`${listId}-sections`}>
              <div id={`${listId}-sections`} role="presentation" className={styles.groupTitle}>
                On this screen
              </div>
              {items.slice(firstSection, afterSections).map((item, i) => option(item, firstSection + i))}
            </div>
            {items.slice(afterSections).map((item, i) => option(item, afterSections + i))}
          </>
        )}
      </div>
      {/* Always mounted, so a screen reader announces the text when it appears. */}
      <p role="status" className={items.length === 0 ? styles.empty : 'sr-only'}>
        {items.length === 0
          ? 'Nothing matches. Type part of a screen name, or a record number.'
          : `${items.length} ${items.length === 1 ? 'choice' : 'choices'}`}
      </p>
      <p className={styles.help}>
        <kbd className={styles.kbd}>{hint}</kbd> opens this anywhere. Up and Down choose, Enter opens, Escape closes.
      </p>
    </>
  );
}
