// A row of the Recent panel (roadmap 5.1): the record's link, with the button that takes it off the list and, while the form on
// the page has a field for a record of its kind, a grip to drag it by and "Use", which puts it there with a press.
import { useRef, useState } from 'react';
import { GripVertical, X } from 'lucide-react';
import { Menu, MenuItem, MenuTrigger, Popover, useDrag } from 'react-aria-components';
import { Button } from '../../components/Button';
import type { RecentRecord } from './api';
import { recentTitle } from './recentList';
import { recordDragItems, useDragForFields, type RecordField } from './recordFields';
import { RecentRow } from './RecentRow';
import styles from './recent.module.css';

export interface PanelRowProps {
  item: RecentRecord;
  when: string;
  /** The fields of the form on the page that take a record of its kind, in the page's order; none for a plain link. */
  fields: readonly RecordField[];
  /** False on a phone, where the panel covers the form: "Use" alone. */
  canDrag: boolean;
  onOpen?: (() => void) | undefined;
  onUse: (fieldId: string) => void;
  onRemove: () => void;
}

/**
 * The button that takes the record off the list stands in the place of the time only while a mouse or a pen points at the row,
 * or the keyboard is on it: a finger on the time, on a computer whose screen can be touched too, opens the record like the
 * rest of the row (`:hover` cannot tell a finger from a mouse there).
 */
export function PanelRow({ item, when, fields, canDrag, onOpen, onUse, onRemove }: PanelRowProps) {
  const [pointedAt, setPointedAt] = useState(false);
  const title = recentTitle(item);
  // A drag under way stays the row's to end, also when the form is no longer edited (its lock ran out, or it was just saved):
  // without the browser's "dragend" the row, and the fields with it, would take it for going on.
  const [held, setHeld] = useState(false);
  const draggable = canDrag && (fields.length > 0 || held);
  // A drag with the mouse begins with the browser's own event; React Aria's keyboard drag has none.
  const byKeyboard = useRef(true);
  const { dragProps, dragButtonProps, isDragging } = useDrag({
    hasDragButton: true,
    isDisabled: !draggable,
    getItems: () => recordDragItems(item),
    getAllowedDropOperations: () => ['copy'],
    onDragStart: () => setHeld(true),
    onDragEnd: () => {
      setHeld(false);
      byKeyboard.current = true;
    },
  });
  useDragForFields(item, isDragging, byKeyboard);
  return (
    <RecentRow
      item={item}
      when={when}
      {...(onOpen && { onOpen })}
      {...(draggable && {
        ...dragProps,
        className: styles.draggable,
        onDragStartCapture: () => (byKeyboard.current = false),
      })}
      data-dragging={isDragging || undefined}
      data-pointed-at={pointedAt || undefined}
      onPointerEnter={(event) => setPointedAt(event.pointerType !== 'touch')}
      onPointerLeave={() => setPointedAt(false)}
      start={
        // For the keyboard and a screen reader: the mouse takes hold of the row anywhere, and passes through it.
        draggable && (
          <Button {...dragButtonProps} variant="quiet" className={styles.grip ?? ''} aria-label={`Drag ${title}`}>
            <GripVertical aria-hidden="true" />
          </Button>
        )
      }
      end={
        <>
          {!item.pinned && (
            <span className={styles.removeAnchor}>
              <Button
                variant="quiet"
                className={styles.remove ?? ''}
                aria-label={`Take ${title} off the list`}
                onPress={onRemove}
              >
                <X aria-hidden="true" />
              </Button>
            </span>
          )}
          {fields.length > 0 && <UseButton title={title} fields={fields} onUse={onUse} />}
        </>
      }
    />
  );
}

/** Puts the record in the form's field of its kind; asks which where there are several. */
function UseButton({ title, fields, onUse }: { title: string } & Pick<PanelRowProps, 'fields' | 'onUse'>) {
  const [only, another] = fields;
  const button = (
    <Button
      className={styles.use ?? ''}
      aria-label={`Use ${title}`}
      {...(only && !another && { onPress: () => onUse(only.id) })}
    >
      Use
    </Button>
  );
  if (!another) return button;
  return (
    <MenuTrigger>
      {button}
      <Popover placement="bottom end" className={styles.useMenu}>
        <Menu onAction={(id) => onUse(String(id))}>
          {fields.map(({ id, label }) => (
            <MenuItem key={id} id={id} className={styles.useItem ?? ''}>
              {label}
            </MenuItem>
          ))}
        </Menu>
      </Popover>
    </MenuTrigger>
  );
}
