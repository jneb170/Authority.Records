// Forms: React Hook Form for state, Zod for what can be checked without the server, and the server as the authority.
// A 400 `validation` from the API lands on the fields it names (applyServerErrors); anything without a field goes
// to the error summary, which lists every error as a link to its field and takes focus when a submit fails.
import { useEffect, useRef, type FormEvent, type ReactNode } from 'react';
import {
  useController,
  type Control,
  type FieldErrors,
  type FieldPath,
  type FieldValues,
  type UseFormReturn,
} from 'react-hook-form';
import { AlertTriangle } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../api/problems';
import { DateTimeField, type DateTimeFieldProps } from './DateTimeField';
import { TextField, type TextFieldProps } from './fields';
import styles from './form.module.css';

/** The id of a form field's control, so the error summary can link to it. */
export const fieldId = (form: string, name: string) => `${form}-${name.replace(/\W/g, '-')}`;

/**
 * Puts a server validation error on the fields it names. `fieldFor` maps the validator's property names
 * (`Details.Description`, `IncidentNum`) to form fields; a name it does not know is returned for the summary.
 * Returns true when the error was a validation error (so the caller shows nothing else).
 */
export function applyServerErrors<T extends FieldValues>(
  error: unknown,
  form: UseFormReturn<T>,
  fieldFor: (serverName: string) => FieldPath<T> | undefined,
): { handled: boolean; unplaced: string[] } {
  if (!(error instanceof ApiProblem) || error.code !== ProblemCodes.validation) return { handled: false, unplaced: [] };
  const unplaced: string[] = [];
  for (const [serverName, messages] of Object.entries(error.problem.errors ?? {})) {
    const message = messages.join(' ');
    const field = fieldFor(serverName);
    if (field) form.setError(field, { type: 'server', message }, { shouldFocus: false });
    else unplaced.push(message);
  }
  if (Object.keys(error.problem.errors ?? {}).length === 0 && error.problem.detail) unplaced.push(error.problem.detail);
  return { handled: true, unplaced };
}

/** The case-insensitive last segment of a server property name: `Details.IncidentNum` → `incidentnum`. */
export function serverFieldKey(serverName: string): string {
  return (serverName.split('.').pop() ?? serverName).toLowerCase();
}

/**
 * The form's errors with those inside its lists (a charge's counts, a checklist note) brought up by their paths, so
 * the error summary lists and links them too: it lists only the errors at the top level.
 */
export function flatErrors<T extends FieldValues>(errors: FieldErrors<T>): FieldErrors<T> {
  const flat: Record<string, { message: string }> = {};
  const walk = (value: unknown, path: string) => {
    if (!value || typeof value !== 'object') return;
    const e = value as { message?: unknown; root?: { message?: unknown } };
    if (typeof e.message === 'string' && e.message) {
      flat[path] = { message: e.message };
      return;
    }
    if (typeof e.root?.message === 'string' && e.root.message) flat[path] = { message: e.root.message };
    for (const [key, child] of Object.entries(value))
      if (key !== 'root' && key !== 'ref') walk(child, `${path}.${key}`);
  };
  for (const [key, value] of Object.entries(errors)) walk(value, key);
  return flat as FieldErrors<T>;
}

export interface ErrorSummaryProps<T extends FieldValues> {
  formId: string;
  errors: FieldErrors<T>;
  /** Labels for the summary's links, by field name. */
  labels: Partial<Record<FieldPath<T>, string>>;
  /** Errors with no field (from the server). */
  other?: string[];
  /** Increments on every failed submit; the summary takes focus each time. */
  submitCount: number;
}

export function ErrorSummary<T extends FieldValues>({
  formId,
  errors,
  labels,
  other = [],
  submitCount,
}: ErrorSummaryProps<T>) {
  const ref = useRef<HTMLDivElement>(null);
  const entries = Object.entries(errors).filter(
    ([, e]) => e && typeof e === 'object' && 'message' in e && e.message,
  ) as [string, { message: string }][];
  const count = entries.length + other.length;

  // Once for each failed submit (its errors may come after it, from the server): never as errors come and go while a field
  // is being corrected, which would take the focus out of it mid-word.
  const focusedFor = useRef(0);
  useEffect(() => {
    if (submitCount === 0) focusedFor.current = 0;
    if (submitCount === focusedFor.current || count === 0) return;
    focusedFor.current = submitCount;
    ref.current?.focus();
  }, [submitCount, count]);

  if (count === 0) return null;
  return (
    <div ref={ref} tabIndex={-1} className={styles.summary} role="alert" aria-labelledby={`${formId}-summary-title`}>
      <AlertTriangle aria-hidden="true" />
      <div>
        <h2 id={`${formId}-summary-title`}>
          {count === 1 ? '1 field needs attention' : `${count} fields need attention`}
        </h2>
        <ul>
          {entries.map(([name, e]) => (
            <li key={name}>
              <a href={`#${fieldId(formId, name)}`} onClick={focusTarget}>
                {labels[name as FieldPath<T>] ?? name}: {e.message}
              </a>
            </li>
          ))}
          {other.map((message) => (
            <li key={message}>{message}</li>
          ))}
        </ul>
      </div>
    </div>
  );
}

function focusTarget(event: React.MouseEvent<HTMLAnchorElement>) {
  const id = event.currentTarget.hash.slice(1);
  const target = document.getElementById(id);
  if (target) {
    event.preventDefault();
    target.focus();
    target.scrollIntoView?.({ block: 'center' });
  }
}

export interface FormTextFieldProps<T extends FieldValues> extends Omit<
  TextFieldProps,
  'value' | 'defaultValue' | 'onChange' | 'error' | 'id' | 'name'
> {
  formId: string;
  name: FieldPath<T>;
  control: Control<T>;
  isReadOnly?: boolean;
  /** Upper-case what was changed when the user leaves the field (a licence number), and ask the keyboard for capitals. */
  upperCase?: boolean;
}

/** A text field bound to React Hook Form, with its id for the error summary and its error tied to it. */
export function FormTextField<T extends FieldValues>({
  formId,
  name,
  control,
  upperCase,
  ...props
}: FormTextFieldProps<T>) {
  const { field, fieldState } = useController({ name, control });
  return (
    <TextField
      {...(upperCase ? { autoCapitalize: 'characters' as const, spellCheck: false } : {})}
      {...props}
      id={fieldId(formId, name)}
      name={name}
      value={(field.value as string | null | undefined) ?? ''}
      onChange={field.onChange}
      onBlur={() => {
        // On leaving, and only a value the user changed, so tabbing through a stored value keeps it (as FormText).
        const value = (field.value as string | null | undefined) ?? '';
        if (upperCase && !props.isReadOnly && fieldState.isDirty && value !== value.toUpperCase()) {
          field.onChange(value.toUpperCase());
        }
        field.onBlur();
      }}
      inputRef={field.ref}
      error={fieldState.error?.message}
    />
  );
}

export interface FormDateTimeFieldProps<T extends FieldValues> extends Omit<
  DateTimeFieldProps,
  'value' | 'onChange' | 'onBlur' | 'error' | 'id' | 'inputRef'
> {
  formId: string;
  name: FieldPath<T>;
  control: Control<T>;
}

/** A date and time (DateTimeField) bound to React Hook Form, with its id for the error summary and its error tied to it. */
export function FormDateTimeField<T extends FieldValues>({
  formId,
  name,
  control,
  ...props
}: FormDateTimeFieldProps<T>) {
  const { field, fieldState } = useController({ name, control });
  return (
    <DateTimeField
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

export interface FormProps {
  id: string;
  label: string;
  onSubmit: (event: FormEvent<HTMLFormElement>) => void;
  children: ReactNode;
  className?: string;
}

/** A form element with no browser validation bubbles: errors are shown by the fields and the summary instead. */
export function Form({ id, label, onSubmit, children, className }: FormProps) {
  return (
    <form id={id} aria-label={label} noValidate onSubmit={onSubmit} className={className}>
      {children}
    </form>
  );
}
