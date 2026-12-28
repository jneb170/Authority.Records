import { useContext, useEffect, useState } from 'react';
import { createPortal } from 'react-dom';
import { List } from 'lucide-react';
import { Menu, MenuItem, MenuTrigger, Popover } from 'react-aria-components';
import { SectionSlot } from '../layout/actionSlot';
import {
  declareSections,
  goToSection,
  sectionInView,
  sectionsOnScreen,
  type ScreenSection,
} from '../layout/screenSections';
import { Button } from './Button';
import styles from './SectionNav.module.css';

/**
 * The "Sections" menu of a long screen (roadmap 1.23 D18), at the start of the bar stuck to the bottom, while the
 * record is read and while it is edited. Choosing a section scrolls to it and focuses its heading. The command palette
 * offers the same sections under "On this screen". For a record with four or more; give it every section the screen can
 * show, each by its heading's id: those not on the page are left out, and the page decides the order.
 */
export function SectionNav({ sections }: { sections: readonly ScreenSection[] }) {
  const slot = useContext(SectionSlot);
  useEffect(() => declareSections(sections), [sections]);
  const menu = (
    <MenuTrigger>
      <Button className={styles.button ?? ''}>
        <List aria-hidden="true" />
        Sections
      </Button>
      <Popover placement="top start" className={styles.popover}>
        <SectionMenu />
      </Popover>
    </MenuTrigger>
  );
  return slot ? createPortal(menu, slot) : menu;
}

const markCurrent = (item: HTMLElement | null) => item?.setAttribute('aria-current', 'location');

/** Mounted when the menu opens, so it lists what is on the page then. */
function SectionMenu() {
  const [sections] = useState(sectionsOnScreen);
  const [current] = useState(() => sectionInView(sections));
  return (
    <Menu aria-label="Sections" className={styles.menu} onAction={(id) => goToSection(String(id))}>
      {sections.map(({ id, label, errors = 0 }) => (
        <MenuItem
          key={id}
          id={id}
          textValue={label}
          className={styles.item}
          // React Aria passes on no aria-current, so it is put on the element.
          ref={id === current ? markCurrent : undefined}
        >
          <span>{label}</span>
          {errors > 0 && (
            <span className={styles.errors}>{errors === 1 ? '1 field to fix' : `${errors} fields to fix`}</span>
          )}
        </MenuItem>
      ))}
    </Menu>
  );
}
