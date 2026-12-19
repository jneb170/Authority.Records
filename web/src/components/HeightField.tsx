// One height box for every screen that takes a person's height (backlog-react-usability item 9): typed as 510, 5-10,
// 5'10" or 70 (components/typedHeight.ts), shown back as 5'10" once left, so the officer sees what was understood. The
// value is the text as typed; the forms read it with heightInches and check it with heightError.
import { useId, useState, type ReactNode } from 'react';
import { Input, Text, TextField as AriaTextField } from 'react-aria-components';
import type { Control, FieldPath, FieldValues } from 'react-hook-form';
import { useController } from 'react-hook-form';
import { FieldLabel } from './fields';
import { fieldId } from './form';
import { heightError, shownHeight } from './typedHeight';
import styles from './fields.module.css';

export const typedHeightHint = 'Type the height as 510, 5-10, 5\'10" or 70 (inches).';

export interface HeightFieldProps {
  /** "Height" unless given (a search range's "Height from"). */
  label?: string;
  description?: ReactNode;
  /** A server or client error for this field. Marks it invalid and is announced with it. */
  error?: string | undefined;
  className?: string;
  /** The input's id, for links to the field (an error summary) and focus. */
  id?: string;
  /** The height as typed, "" for none. */
  value: string;
  onChange: (value: string) => void;
  onBlur?: () => void;
  isReadOnly?: boolean;
  isDisabled?: boolean;
  /** For React Hook Form (its field.ref): focus moves here when the field is invalid. */
  inputRef?: (el: HTMLInputElement | null) => void;
}

export function HeightField({
  label = 'Height',
  description,
  error,
  className,
  id,
  value,
  onChange,
  onBlur,
  isReadOnly,
  isDisabled,
  inputRef,
}: HeightFieldProps) {
  const baseId = useId();
  const hintId = `${baseId}-hint`;
  const errorId = `${baseId}-error`;
  // Set when the box is left, cleared by the next keystroke: the field's own message waits until then.
  const [left, setLeft] = useState(false);

  const leave = () => {
    const shown = shownHeight(value);
    if (!isReadOnly && !isDisabled && shown !== value) onChange(shown);
    setLeft(true);
    onBlur?.();
  };

  const own = left ? heightError(value) : undefined;
  const shownError = own ?? error;
  return (
    <AriaTextField
      value={value}
      onChange={(next) => {
        setLeft(false);
        onChange(next);
      }}
      onBlur={leave}
      isReadOnly={isReadOnly}
      isDisabled={isDisabled}
      isInvalid={Boolean(shownError)}
      validationBehavior="aria"
      aria-describedby={[hintId, shownError ? errorId : undefined].filter(Boolean).join(' ')}
      className={[styles.field, className].filter(Boolean).join(' ')}
    >
      <FieldLabel label={label} />
      {/* Digits cover every height (510, 70), so a phone shows its number pad; a keyboard can type 5'10" or 5-10. */}
      <Input
        ref={inputRef}
        id={id}
        className={`${styles.control} ${styles.mono}`}
        placeholder="510"
        inputMode="numeric"
        autoComplete="off"
        spellCheck={false}
        maxLength={20}
      />
      <span id={hintId} className="sr-only">
        {typedHeightHint}
      </span>
      {description && (
        <Text slot="description" className={styles.description}>
          {description}
        </Text>
      )}
      {shownError && (
        // The field's own message appears as the box is left, so it is announced; a form's other errors are announced
        // by its error summary, as TextField's are. A new node when the kind changes, so the alert is announced.
        <p key={own ? 'typed' : 'form'} id={errorId} className={styles.error} role={own ? 'alert' : undefined}>
          {shownError}
        </p>
      )}
    </AriaTextField>
  );
}

export interface FormHeightFieldProps<T extends FieldValues> extends Omit<
  HeightFieldProps,
  'value' | 'onChange' | 'onBlur' | 'error' | 'id' | 'inputRef'
> {
  formId: string;
  name: FieldPath<T>;
  control: Control<T>;
}

/** A height (HeightField) bound to React Hook Form, with its id for the error summary and its error tied to it. */
export function FormHeightField<T extends FieldValues>({ formId, name, control, ...props }: FormHeightFieldProps<T>) {
  const { field, fieldState } = useController({ name, control });
  return (
    <HeightField
      {...props}
      id={fieldId(formId, name)}
      value={(field.value as string | null | undefined) ?? ''}
      onChange={field.onChange}
      onBlur={field.onBlur}
      inputRef={field.ref}
      error={fieldState.error?.message}
    />
  );
}
