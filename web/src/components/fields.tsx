import type React from 'react';
import { useId, type ReactNode } from 'react';
import {
  Button as AriaButton,
  Checkbox as AriaCheckbox,
  FieldError,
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
import { Check, ChevronDown } from 'lucide-react';
import styles from './fields.module.css';

interface FieldChrome {
  label: string;
  description?: ReactNode;
  /** A server or client error for this field. Marks the control invalid and is announced with it. */
  error?: string;
  isRequired?: boolean;
  className?: string;
  /** The control's id, for links to it (an error summary). Generated when absent. */
  id?: string;
}

/** The label with its required marker: hidden from screen readers and spelled out for them instead. */
function FieldLabel({ label, isRequired }: { label: string; isRequired?: boolean | undefined }) {
  return (
    <Label className={styles.label}>
      {label}
      {isRequired && (
        <>
          <span aria-hidden="true" className={styles.required}>
            *
          </span>
          <span className="sr-only">&nbsp;(required)</span>
        </>
      )}
    </Label>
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
  type?: 'text' | 'search' | 'date' | 'datetime-local' | 'email' | 'password';
  placeholder?: string;
  autoComplete?: string;
  maxLength?: number;
  mono?: boolean;
  multiline?: boolean;
  rows?: number;
  name?: string;
  /** Only where the dialog pattern puts focus on the field (a dialog that opens to ask for it). */
  autoFocus?: boolean;
  /** React Aria's: the key stops here unless the handler calls `continuePropagation()`. */
  onKeyDown?: AriaTextFieldProps['onKeyDown'];
}

export function TextField({
  label,
  description,
  error,
  isRequired,
  className,
  type = 'text',
  mono,
  multiline,
  rows = 4,
  placeholder,
  autoComplete,
  id,
  inputRef,
  ...props
}: TextFieldProps) {
  return (
    <AriaTextField
      {...props}
      type={type}
      isRequired={isRequired}
      isInvalid={Boolean(error)}
      validationBehavior="aria"
      className={[styles.field, className].filter(Boolean).join(' ')}
    >
      <FieldLabel label={label} isRequired={isRequired} />
      {multiline ? (
        <TextArea
          ref={inputRef}
          id={id}
          className={`${styles.control} ${styles.textarea}`}
          rows={rows}
          placeholder={placeholder}
        />
      ) : (
        <Input
          ref={inputRef}
          id={id}
          className={[styles.control, mono ? styles.mono : ''].join(' ')}
          placeholder={placeholder}
          autoComplete={autoComplete}
        />
      )}
      {description && (
        <Text slot="description" className={styles.description}>
          {description}
        </Text>
      )}
      <FieldError className={styles.error}>{error}</FieldError>
    </AriaTextField>
  );
}

export interface SelectFieldProps extends FieldChrome {
  options: { id: string; label: string }[];
  selectedKey?: string;
  defaultSelectedKey?: string;
  onSelectionChange?: (key: string) => void;
  placeholder?: string;
  isDisabled?: boolean;
}

export function SelectField({
  label,
  description,
  error,
  isRequired,
  className,
  options,
  onSelectionChange,
  placeholder,
  id,
  ...props
}: SelectFieldProps) {
  return (
    <Select
      {...props}
      placeholder={placeholder}
      isRequired={isRequired}
      isInvalid={Boolean(error)}
      validationBehavior="aria"
      onSelectionChange={(key) => onSelectionChange?.(String(key))}
      className={[styles.field, className].filter(Boolean).join(' ')}
    >
      <FieldLabel label={label} isRequired={isRequired} />
      <AriaButton id={id} className={`${styles.control} ${styles.selectButton}`}>
        <SelectValue />
        <ChevronDown aria-hidden="true" className={styles.chevron} />
      </AriaButton>
      {description && (
        <Text slot="description" className={styles.description}>
          {description}
        </Text>
      )}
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

export interface CheckboxFieldProps {
  label: ReactNode;
  /** A hint beside the box, tied to it with `aria-describedby`. */
  description?: ReactNode;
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
export function CheckboxField({ label, description, error, className, inputRef, ...props }: CheckboxFieldProps) {
  const baseId = useId();
  const descriptionId = description ? `${baseId}-description` : undefined;
  const errorId = error ? `${baseId}-error` : undefined;
  const describedBy = [descriptionId, errorId].filter(Boolean).join(' ') || undefined;
  return (
    <div className={styles.checkboxField}>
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
