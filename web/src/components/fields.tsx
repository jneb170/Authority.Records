import type React from 'react';
import { useId, useMemo, useRef, useState, type ReactNode } from 'react';
import {
  Button as AriaButton,
  Checkbox as AriaCheckbox,
  ComboBox,
  DropZone,
  FieldError,
  FileTrigger,
  Input,
  Label,
  ListBox,
  ListBoxItem,
  Popover,
  Select,
  SelectValue,
  Text,
  TextArea,
  TextField as AriaTextField,
  type TextFieldProps as AriaTextFieldProps,
} from 'react-aria-components';
import { Check, ChevronDown, Paperclip } from 'lucide-react';
import { FieldHelpText, InfoTip } from './InfoTip';
import infoTipStyles from './InfoTip.module.css';
import { filterOptions, longListSize, prepareOptions } from './optionFilter';
import { isStandIn, StandIn } from './Value';
import styles from './fields.module.css';

interface FieldChrome {
  label: string;
  /** What stays visible under the field: an error-like note, a warning, a caution, a time zone, a count, a preview. */
  description?: ReactNode;
  /**
   * Help a user needs once (what the field is for, how it is used): shown from the (i) beside the label (`InfoTip`)
   * and read with the field by a screen reader, as a description is.
   */
  help?: ReactNode;
  /** A server or client error for this field. Marks the control invalid and is announced with it. */
  error?: string;
  isRequired?: boolean;
  className?: string;
  /** The control's id, for links to it (an error summary). Generated when absent. */
  id?: string;
}

/** The label with its required marker: hidden from screen readers and spelled out for them instead. */
export function FieldLabel({
  label,
  isRequired,
  help,
}: {
  label: string;
  isRequired?: boolean | undefined;
  /** The field's help: an (i) beside the label opens it (`InfoTip`). */
  help?: ReactNode;
}) {
  const text = (
    <Label className={styles.label}>
      {label}
      <RequiredMarker isRequired={isRequired} />
    </Label>
  );
  return help ? (
    <LabelRow label={label} help={help}>
      {text}
    </LabelRow>
  ) : (
    text
  );
}

/** The required marker after a label: hidden from screen readers and spelled out for them instead. */
export function RequiredMarker({ isRequired }: { isRequired?: boolean | undefined }) {
  if (!isRequired) return null;
  return (
    <>
      <span aria-hidden="true" className={styles.required}>
        *
      </span>
      <span className="sr-only">&nbsp;(required)</span>
    </>
  );
}

/** A label and, beside it, the (i) that opens the field's help; just the label when there is no help. */
export function LabelRow({ label, help, children }: { label: string; help?: ReactNode; children: ReactNode }) {
  if (!help) return <>{children}</>;
  return (
    <div className={infoTipStyles.labelRow}>
      {children}
      <InfoTip label={label}>{help}</InfoTip>
    </div>
  );
}

/**
 * A React Aria field's description slot: the visible description, and the help visually hidden after it, so a screen
 * reader reads both with the field. Nothing when there is neither.
 */
export function FieldDescription({ description, help }: { description?: ReactNode; help?: ReactNode }) {
  if (!description && !help) return null;
  return (
    <Text slot="description" className={description ? styles.description : 'sr-only'}>
      {description}
      {help && (description ? <FieldHelpText help={help} /> : help)}
    </Text>
  );
}

export interface TextFieldProps extends FieldChrome {
  value?: string;
  defaultValue?: string;
  onChange?: (value: string) => void;
  onBlur?: () => void;
  /** For React Hook Form: focus moves here when the field is invalid. */
  inputRef?: React.Ref<HTMLInputElement & HTMLTextAreaElement>;
  isReadOnly?: boolean;
  isDisabled?: boolean;
  /** A date and time is a DateTimeField (the time typed as 1430, 14:30 or 2:30p, and Now), not a datetime-local input. */
  type?: 'text' | 'search' | 'date' | 'email' | 'password' | 'tel';
  placeholder?: string;
  /**
   * `off` unless given: a browser must not offer the officer's own address or name for a suspect's (spec 1.23, D11).
   * Give a token only where the field holds the signed-in user's own value (a password, a one-time code).
   */
  autoComplete?: string;
  /** What the on-screen keyboard shows: `numeric` for a record number, ZIP, height, weight, year or badge (D11). */
  inputMode?: 'none' | 'text' | 'decimal' | 'numeric' | 'tel' | 'search' | 'email' | 'url';
  /** The label of the on-screen keyboard's Enter key: `search` in a search box, `next` between fields, `done`. */
  enterKeyHint?: 'enter' | 'done' | 'go' | 'next' | 'previous' | 'search' | 'send';
  /** `characters` for a plate, VIN, licence number or statute; `words` for a person's or place's name (D11). */
  autoCapitalize?: 'off' | 'none' | 'on' | 'sentences' | 'words' | 'characters';
  /** `false` for a code, plate, number or name, so the keyboard neither marks nor corrects it. */
  spellCheck?: boolean;
  maxLength?: number;
  mono?: boolean;
  /** What a read-only field shows is the app's, not an entry ("None" for an empty picklist): see `StandIn`. */
  standIn?: boolean;
  multiline?: boolean;
  rows?: number;
  name?: string;
  /** Only where the dialog pattern puts focus on the field (a dialog that opens to ask for it). */
  autoFocus?: boolean;
  /** React Aria's: the key stops here unless the handler calls `continuePropagation()`. */
  onKeyDown?: AriaTextFieldProps['onKeyDown'];
  /** Pasted text, before the input takes it (a list of evidence tags, whose line breaks a one-line box would drop). */
  onPaste?: AriaTextFieldProps['onPaste'];
}

export function TextField({
  label,
  description,
  help,
  error,
  isRequired,
  className,
  type = 'text',
  mono,
  standIn,
  multiline,
  rows = 4,
  placeholder,
  autoComplete = 'off',
  inputMode,
  enterKeyHint,
  autoCapitalize,
  spellCheck,
  id,
  inputRef,
  ...props
}: TextFieldProps) {
  // On the input or text area itself, so each reaches the element the on-screen keyboard reads.
  // iOS corrects a word by `autocorrect` alone: not marking it is not enough.
  const autoCorrect = spellCheck === false ? 'off' : undefined;
  const keyboard = { inputMode, enterKeyHint, autoCapitalize, autoCorrect, spellCheck, autoComplete };
  // Not an entry (fields.module.css): what a read-only field says where it holds nothing ("Not answered", "—"), and
  // the browser's own "mm/dd/yyyy" in an empty date.
  const quiet = {
    'data-stand-in': props.isReadOnly && (standIn || isStandIn(props.value)) ? true : undefined,
    'data-empty': type === 'date' && props.value === '' ? true : undefined,
  };
  return (
    <AriaTextField
      {...props}
      type={type}
      isRequired={isRequired}
      isInvalid={Boolean(error)}
      validationBehavior="aria"
      className={[styles.field, className].filter(Boolean).join(' ')}
    >
      <FieldLabel label={label} isRequired={isRequired} help={help} />
      {multiline ? (
        <TextArea
          ref={inputRef}
          id={id}
          className={`${styles.control} ${styles.textarea}`}
          rows={rows}
          placeholder={placeholder}
          {...keyboard}
          {...quiet}
        />
      ) : (
        <Input
          ref={inputRef}
          id={id}
          className={[styles.control, mono ? styles.mono : ''].join(' ')}
          placeholder={placeholder}
          {...keyboard}
          {...quiet}
        />
      )}
      <FieldDescription description={description} help={help} />
      <FieldError className={styles.error}>{error}</FieldError>
    </AriaTextField>
  );
}

export interface SelectFieldProps extends FieldChrome {
  options: { id: string; label: string }[];
  /** The choice; null when the screen holds none, which clears one shown before. Undefined leaves the choice to the field. */
  selectedKey?: string | null;
  defaultSelectedKey?: string;
  onSelectionChange?: (key: string) => void;
  /**
   * Its list closed with the focus still in the field, whatever was chosen, also the choice it had: for a screen that then puts
   * the focus elsewhere.
   */
  onClose?: () => void;
  placeholder?: string;
  isDisabled?: boolean;
}

export function SelectField({
  label,
  description,
  help,
  error,
  isRequired,
  className,
  options,
  onSelectionChange,
  onClose,
  placeholder,
  id,
  ...props
}: SelectFieldProps) {
  if (options.length > longListSize)
    return (
      <LongSelectField
        {...props}
        label={label}
        description={description}
        help={help}
        error={error}
        isRequired={isRequired}
        className={className}
        options={options}
        onSelectionChange={onSelectionChange}
        onClose={onClose}
        placeholder={placeholder}
        id={id}
      />
    );
  return (
    <Select
      {...props}
      placeholder={placeholder}
      isRequired={isRequired}
      isInvalid={Boolean(error)}
      validationBehavior="aria"
      onSelectionChange={(key) => onSelectionChange?.(String(key))}
      onOpenChange={(isOpen) => {
        if (!isOpen) onClose?.();
      }}
      className={[styles.field, className].filter(Boolean).join(' ')}
    >
      <FieldLabel label={label} isRequired={isRequired} help={help} />
      <AriaButton id={id} className={`${styles.control} ${styles.selectButton}`}>
        {/* "Not set" chosen is still the app's word for nothing chosen, as the prompt is; so is the option that holds
            no value ("Any status", "No unit"), whatever a screen calls it. */}
        <SelectValue>
          {({ defaultChildren, selectedText, state }) =>
            isStandIn(selectedText) || state.selectedKey === '' ? <StandIn>{defaultChildren}</StandIn> : defaultChildren
          }
        </SelectValue>
        <ChevronDown aria-hidden="true" className={styles.chevron} />
      </AriaButton>
      <FieldDescription description={description} help={help} />
      <FieldError className={styles.error}>{error}</FieldError>
      <Popover className={styles.popover}>
        <ListBox className={styles.listbox}>
          {options.map((o) => (
            <ListBoxItem key={o.id} id={o.id} className={styles.option}>
              {o.label}
            </ListBoxItem>
          ))}
        </ListBox>
      </Popover>
    </Select>
  );
}

const moreKey = '__select-field-more__';

/** The text typed into `before` to make `after`, when `after` is `before` with letters added at one place. */
function insertedInto(before: string, after: string): string | null {
  if (after.length <= before.length) return null;
  let start = 0;
  while (start < before.length && before[start] === after[start]) start += 1;
  const tail = before.length - start;
  if (after.slice(after.length - tail) !== before.slice(start)) return null;
  return after.slice(start, after.length - tail);
}

type LongEntry = { id: string; label: string; more?: true };

/**
 * A SelectField over a list longer than `longListSize` (the NCIC vehicle and gun makes run to thousands): a combobox
 * that shows the best `shownMatches` matches for what is typed, by code or by any word of the name, rather than a
 * list of every option, which takes seconds to open and to scroll. The chosen option and the empty one ("Not set",
 * "Any") are always in the list, so the choice can be read back and cleared. Leaving the box with a code typed in
 * full chooses that code; anything else typed is dropped and the choice stays as it was.
 */
function LongSelectField({
  label,
  description,
  help,
  error,
  isRequired,
  className,
  options,
  selectedKey,
  defaultSelectedKey,
  onSelectionChange,
  onClose,
  placeholder,
  isDisabled,
  id,
}: SelectFieldProps) {
  const box = useRef<HTMLInputElement>(null);
  // Tab was pressed with the list open, which closes it before the focus moves on.
  const tabbed = useRef(false);
  const [ownKey, setOwnKey] = useState(defaultSelectedKey ?? null);
  const current = selectedKey === undefined ? ownKey : selectedKey;
  // The text typed since the last choice; null while the box shows the choice itself.
  const [query, setQuery] = useState<string | null>(null);
  const empty = options.find((o) => o.id === '');
  const prepared = useMemo(() => prepareOptions(options.filter((o) => o.id !== '')), [options]);
  const chosen = current === null ? undefined : options.find((o) => o.id === current);
  // What the box shows while nothing is typed: the choice's name, or a code not in the list as it is.
  const shownText = chosen?.label ?? current ?? '';
  const { shown, total } = useMemo(() => filterOptions(prepared, query ?? ''), [prepared, query]);

  const entries: LongEntry[] = [];
  if (empty) entries.push(empty);
  entries.push(...shown);
  if (chosen && chosen.id !== '' && !shown.some((o) => o.id === chosen.id)) entries.push(chosen);
  if (total > shown.length)
    entries.push({
      id: moreKey,
      label: `${shown.length} of ${total.toLocaleString()} shown. Type more of the code or name to narrow the list.`,
      more: true,
    });

  // The name of an option just chosen: React Aria writes it into the box in the same event, before this field has
  // rendered the choice, and that is not text typed.
  const justChosen = useRef<string | null>(null);
  const choose = (key: string) => {
    justChosen.current = options.find((o) => o.id === key)?.label ?? null;
    setQuery(null);
    if (selectedKey === undefined) setOwnKey(key);
    if (key !== current) onSelectionChange?.(key);
  };

  // Leaving the box with a code typed in full chooses it; other text is dropped and the choice stays.
  const leave = () => {
    if (query === null) return;
    const typed = query.trim().toLowerCase();
    const exact = typed ? options.find((o) => o.id !== '' && o.id.toLowerCase() === typed) : undefined;
    if (exact) choose(exact.id);
    else setQuery(null);
  };

  return (
    <ComboBox
      items={entries}
      inputValue={query ?? shownText}
      onInputChange={(text) => {
        if (text === shownText || text === justChosen.current) setQuery(null);
        // Typed into the choice shown in the box (a click put the caret inside it): the typed letters are a new
        // search, not an edit of the name.
        else if (query === null && shownText) setQuery(insertedInto(shownText, text) ?? text);
        else setQuery(text);
        justChosen.current = null;
      }}
      selectedKey={current}
      onSelectionChange={(key) => {
        if (key !== null && key !== moreKey) choose(String(key));
      }}
      onOpenChange={(isOpen, trigger) => {
        // The chevron opens the list from the top, not narrowed to the choice's own name.
        if (isOpen && trigger === 'manual') setQuery(null);
        if (isOpen) tabbed.current = false;
        // Leaving the box closes the list as well, on the way to where the user went.
        if (!isOpen && !tabbed.current && document.activeElement === box.current) onClose?.();
      }}
      disabledKeys={[moreKey]}
      allowsEmptyCollection
      isRequired={isRequired}
      isDisabled={isDisabled}
      isInvalid={Boolean(error)}
      validationBehavior="aria"
      className={[styles.field, className].filter(Boolean).join(' ')}
    >
      <FieldLabel label={label} isRequired={isRequired} help={help} />
      <div
        className={styles.comboControl}
        onKeyDownCapture={(e) => {
          tabbed.current = e.key === 'Tab';
        }}
      >
        <Input
          ref={box}
          id={id}
          className={`${styles.control} ${styles.comboInput}`}
          // The empty option's name ("Not set", "Any") in the box is the app's word, as in the short list.
          data-stand-in={query === null && current === '' ? true : undefined}
          placeholder={placeholder}
          autoComplete="off"
          spellCheck={false}
          // Typing replaces the choice shown in the box rather than adding to it: the choice is selected on focus.
          onFocus={(e) => {
            if (query === null) e.currentTarget.select();
          }}
          // On Tab and Enter as well as on blur: React Aria puts the choice back in the box on those keys, before
          // the blur. Not when an option is highlighted: React Aria has just chosen it.
          onKeyDown={(e) => {
            if ((e.key === 'Tab' || e.key === 'Enter') && !e.currentTarget.getAttribute('aria-activedescendant'))
              leave();
          }}
          onBlur={leave}
        />
        <AriaButton className={styles.comboButton} aria-label="Show choices">
          <ChevronDown aria-hidden="true" className={styles.chevron} />
        </AriaButton>
      </div>
      <FieldDescription description={description} help={help} />
      <FieldError className={styles.error}>{error}</FieldError>
      <Popover className={`${styles.popover} ${styles.longPopover}`}>
        <ListBox<LongEntry>
          className={styles.listbox}
          renderEmptyState={() => <p className={styles.noMatches}>No matches.</p>}
        >
          {(entry) => (
            <ListBoxItem id={entry.id} textValue={entry.label} className={entry.more ? styles.moreNote : styles.option}>
              {entry.label}
            </ListBoxItem>
          )}
        </ListBox>
      </Popover>
    </ComboBox>
  );
}

export interface CheckboxFieldProps {
  label: ReactNode;
  /** A note beside the box that stays visible, tied to it with `aria-describedby`. */
  description?: ReactNode;
  /** Help, from an (i) beside the box (`InfoTip`), and read with the box. Shown from an (i) only with a text label, which describes it; with another label it is only read with the box. */
  help?: ReactNode;
  /** An error for this box: marks it invalid and is announced as its description. An error summary links here by `id`. */
  error?: string;
  isSelected?: boolean;
  onChange?: (selected: boolean) => void;
  onBlur?: () => void;
  isReadOnly?: boolean;
  isDisabled?: boolean;
  isRequired?: boolean;
  id?: string;
  className?: string;
  inputRef?: React.Ref<HTMLLabelElement>;
}

/**
 * A checkbox with its label as the hit area (at least the touch target), keyboard-operable with Space. A plain React
 * Aria Checkbox has no description slot, so the hint and the error are tied to the input here, as the text fields do.
 */
export function CheckboxField({ label, description, help, error, className, inputRef, ...props }: CheckboxFieldProps) {
  const baseId = useId();
  const descriptionId = description ? `${baseId}-description` : undefined;
  const helpId = help ? `${baseId}-help` : undefined;
  const errorId = error ? `${baseId}-error` : undefined;
  const describedBy = [descriptionId, helpId, errorId].filter(Boolean).join(' ') || undefined;
  const box = (
    <AriaCheckbox
      ref={inputRef}
      {...props}
      isInvalid={Boolean(error)}
      aria-describedby={describedBy}
      className={[styles.checkbox, className].filter(Boolean).join(' ')}
    >
      {({ isSelected }) => (
        <>
          <span className={styles.checkboxBox} aria-hidden="true">
            {isSelected && <Check />}
          </span>
          <span>{label}</span>
        </>
      )}
    </AriaCheckbox>
  );
  return (
    <div className={styles.checkboxField}>
      {help && typeof label === 'string' ? (
        <LabelRow label={label} help={help}>
          {box}
        </LabelRow>
      ) : (
        box
      )}
      {help && (
        <span id={helpId} className="sr-only">
          {help}
        </span>
      )}
      {description && (
        <p id={descriptionId} className={`${styles.description} ${styles.checkboxNote}`}>
          {description}
        </p>
      )}
      {error && (
        <p id={errorId} role="alert" className={`${styles.error} ${styles.checkboxNote}`}>
          {error}
        </p>
      )}
    </div>
  );
}

export interface FileFieldProps {
  label: string;
  description?: ReactNode;
  /** Help, from an (i) beside the label (`InfoTip`), and read with the button. */
  help?: ReactNode;
  /** A server or client error for the file: announced, and tied to the button that chooses it. */
  error?: string;
  isRequired?: boolean;
  /** The content types the system's file picker offers (`accept`); a file of another type may still be dropped. */
  acceptedFileTypes?: readonly string[];
  /** The file chosen, if any. */
  file: File | undefined;
  onChange: (file: File) => void;
  isDisabled?: boolean;
  /** The choose button's id, for links to it (an error summary). Generated when absent. */
  id?: string;
  /** How the chosen file is described under the button: its name and size, by default its name. */
  describeFile?: (file: File) => string;
  /** Only where the dialog pattern puts focus on the field (a dialog that opens to ask for it). */
  focusOnOpen?: boolean;
}

/**
 * One file, chosen with a button that opens the system's picker (React Aria's FileTrigger, keyboard first) or dropped on
 * the field (DropZone, which also takes a paste from the keyboard): never drag-only. The label names the group and the
 * button; the chosen file, the hint and the error are read with the button.
 */
export function FileField({
  label,
  description,
  help,
  error,
  isRequired,
  acceptedFileTypes,
  file,
  onChange,
  isDisabled,
  id,
  describeFile = (f) => f.name,
  focusOnOpen,
}: FileFieldProps) {
  const baseId = useId();
  const buttonId = id ?? `${baseId}-choose`;
  const labelId = `${baseId}-label`;
  const chosenId = `${baseId}-chosen`;
  const descriptionId = description ? `${baseId}-description` : undefined;
  const helpId = help ? `${baseId}-help` : undefined;
  const errorId = error ? `${baseId}-error` : undefined;
  const describedBy = [chosenId, descriptionId, helpId, errorId].filter(Boolean).join(' ');
  return (
    <div className={styles.field} role="group" aria-labelledby={labelId} data-invalid={error ? true : undefined}>
      <LabelRow label={label} help={help}>
        <span id={labelId} className={styles.label}>
          {label}
          <RequiredMarker isRequired={isRequired} />
        </span>
      </LabelRow>
      <DropZone
        className={styles.dropZone}
        isDisabled={isDisabled}
        aria-label={`${label}: drop a file here`}
        // Any file may be dropped (no getDropOperation): the form's own check says what is wrong with one, which a
        // refused drop would not.
        onDrop={async (e) => {
          const item = e.items.find((i) => i.kind === 'file');
          if (item?.kind === 'file') onChange(await item.getFile());
        }}
      >
        <FileTrigger
          acceptedFileTypes={acceptedFileTypes ? [...acceptedFileTypes] : undefined}
          onSelect={(files) => {
            const chosen = files?.[0];
            if (chosen) onChange(chosen);
          }}
        >
          <AriaButton
            id={buttonId}
            // The dialog pattern: the first field takes the focus when its dialog opens.
            // eslint-disable-next-line jsx-a11y/no-autofocus
            autoFocus={focusOnOpen}
            isDisabled={isDisabled}
            aria-labelledby={`${labelId} ${buttonId}`}
            aria-describedby={describedBy}
            // A refused form focuses this button, not the drop zone's visually hidden one that comes first.
            data-error-focus
            className={styles.fileButton}
          >
            <Paperclip aria-hidden="true" />
            {file ? 'Choose another file' : 'Choose a file'}
          </AriaButton>
        </FileTrigger>
        <span className={styles.description}>or drop one here</span>
      </DropZone>
      <p id={chosenId} className={styles.fileChosen} data-chosen={file ? true : undefined}>
        {file ? describeFile(file) : 'No file chosen.'}
      </p>
      {description && (
        <p id={descriptionId} className={styles.description}>
          {description}
        </p>
      )}
      {help && (
        <span id={helpId} className="sr-only">
          {help}
        </span>
      )}
      {error && (
        <p id={errorId} role="alert" className={styles.error}>
          {error}
        </p>
      )}
    </div>
  );
}
