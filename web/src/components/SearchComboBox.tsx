// A search-as-you-type chooser over server results (React Aria ComboBox): the caller owns the typed text and the
// results (a TanStack query keyed on the text), this component owns the keyboard and the announcements. Choosing an
// option calls onChoose; it is a chooser, not a select, so it keeps no selection of its own. An optional trailing
// action ("New location…") is an option like the others, reachable with the arrow keys, offered only once the search
// for the current text has answered: ArrowDown and Enter typed before then choose nothing, rather than the action.
// Escape closes the list and is left to the combobox: useShortcuts ignores keys typed in one (layout/shortcuts.ts),
// so the agency's Release key (Escape by default) never releases a lock from inside a picker.
import type { Key, ReactNode } from 'react';
import { ComboBox, FieldError, Input, ListBox, ListBoxItem, Popover } from 'react-aria-components';
import { FieldDescription, FieldLabel } from './fields';
import fieldStyles from './fields.module.css';
import styles from './SearchComboBox.module.css';

const actionKey = '__search-combobox-action__';

export interface SearchComboBoxProps<T> {
  label: string;
  description?: ReactNode;
  /** Help, from an (i) beside the label (`InfoTip`), and read with the box. */
  help?: ReactNode;
  error?: string | undefined;
  isRequired?: boolean;
  isDisabled?: boolean;
  /** The input's id, for links to it (an error summary, a readiness item). */
  id?: string;
  placeholder?: string;
  /** What the on-screen keyboard starts with (roadmap 1.23, D11): `words` for a name or a place, `characters` for a plate or serial. */
  autoCapitalize?: 'words' | 'characters' | undefined;
  inputValue: string;
  onInputChange: (value: string) => void;
  items: readonly T[];
  getKey: (item: T) => string;
  /** The option's accessible text (what a screen reader reads and type-ahead matches). */
  textValue: (item: T) => string;
  renderItem: (item: T) => ReactNode;
  onChoose: (item: T) => void;
  /**
   * An extra option after the results, such as "New location…". Not offered while `isLoading`: the user who types
   * and presses ArrowDown, Enter before the answer means a result, and would otherwise land in the action.
   */
  action?: { label: string; onAction: () => void } | undefined;
  /** True while results for the current text are on their way. */
  isLoading?: boolean;
  /** Shown when there are no results (and no action). */
  emptyText?: string;
  /**
   * How many characters start a search. Below it the list stays closed even when empty: after a choice clears the
   * text, an open list would keep the rest of the page hidden from screen readers.
   */
  minLength?: number;
  className?: string;
}

type Entry<T> = { key: string; item?: T };

export function SearchComboBox<T>({
  label,
  description,
  help,
  error,
  isRequired,
  isDisabled,
  id,
  placeholder,
  autoCapitalize,
  inputValue,
  onInputChange,
  items,
  getKey,
  textValue,
  renderItem,
  onChoose,
  action,
  isLoading,
  emptyText = 'No matches.',
  minLength = 2,
  className,
}: SearchComboBoxProps<T>) {
  const entries: Entry<T>[] = items.map((item) => ({ key: getKey(item), item }));
  if (action && !isLoading) entries.push({ key: actionKey });

  const choose = (key: Key | null) => {
    if (key === null) return;
    if (key === actionKey) {
      action?.onAction();
      return;
    }
    const chosen = items.find((i) => getKey(i) === key);
    if (chosen !== undefined) onChoose(chosen);
  };

  return (
    <ComboBox
      items={entries}
      inputValue={inputValue}
      onInputChange={onInputChange}
      selectedKey={null}
      onSelectionChange={choose}
      menuTrigger="input"
      allowsEmptyCollection={inputValue.trim().length >= minLength}
      allowsCustomValue
      isRequired={isRequired}
      isDisabled={isDisabled}
      isInvalid={Boolean(error)}
      validationBehavior="aria"
      className={[fieldStyles.field, className].filter(Boolean).join(' ')}
    >
      <FieldLabel label={label} isRequired={isRequired} help={help} />
      {/* React Aria turns the corrections of a combobox's input off itself. */}
      <Input id={id} className={fieldStyles.control} placeholder={placeholder} autoCapitalize={autoCapitalize} />
      <FieldDescription description={description} help={help} />
      <FieldError className={fieldStyles.error}>{error}</FieldError>
      <Popover className={`${fieldStyles.popover} ${styles.popover}`}>
        <ListBox<Entry<T>>
          className={fieldStyles.listbox}
          renderEmptyState={() => <p className={styles.empty}>{isLoading ? 'Searching…' : emptyText}</p>}
        >
          {(entry) =>
            entry.item === undefined ? (
              <ListBoxItem
                id={entry.key}
                textValue={action?.label}
                className={`${fieldStyles.option} ${styles.action}`}
              >
                {action?.label}
              </ListBoxItem>
            ) : (
              <ListBoxItem id={entry.key} textValue={textValue(entry.item)} className={fieldStyles.option}>
                {renderItem(entry.item)}
              </ListBoxItem>
            )
          }
        </ListBox>
      </Popover>
    </ComboBox>
  );
}
