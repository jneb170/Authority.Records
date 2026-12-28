// One answer of a few, all on screen: a labelled group of radio buttons, for a question an officer answers with one tap
// (a stop's data: yes or no, or a short fixed list). A longer or an optional list is a SelectField. An answer can be
// changed and not taken back, as with any radio group. Options that say what they are stand one under the other.
import { useEffect, useId, useRef, type ReactNode } from 'react';
import { Radio, RadioGroup } from 'react-aria-components';
import { FieldLabel } from './fields';
import styles from './ChoiceField.module.css';
import { isStandIn } from './Value';

export interface ChoiceFieldProps {
  label: string;
  options: readonly { id: string; label: string; description?: string }[];
  /** The option chosen; "" while the question is not answered. */
  value: string;
  onChange: (id: string) => void;
  /** Stays visible under the question. */
  description?: ReactNode;
  /** Help, from an (i) beside the question (`InfoTip`), and read with it. */
  help?: ReactNode;
  error?: string | undefined;
  isRequired?: boolean;
  isReadOnly?: boolean;
  /** The name a plain form posts the answer under. */
  name?: string;
  /** The id of the group, for links to it (an error summary), which focus it. */
  id?: string | undefined;
}

export function ChoiceField({
  label,
  options,
  value,
  onChange,
  description,
  help,
  error,
  isRequired = false,
  isReadOnly = false,
  name,
  id,
}: ChoiceFieldProps) {
  const errorId = useId();
  const descriptionId = useId();
  const helpId = useId();
  const optionId = useId();
  const describedBy = [description ? descriptionId : '', help ? helpId : '', error ? errorId : '']
    .filter(Boolean)
    .join(' ');
  // An error summary's link focuses the question's id: the answer chosen, or the first, takes the focus.
  const group = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const element = group.current;
    const forward = () =>
      (element?.querySelector<HTMLInputElement>('input:checked') ?? element?.querySelector('input'))?.focus();
    element?.addEventListener('focus', forward);
    return () => element?.removeEventListener('focus', forward);
  }, []);
  return (
    <div ref={group} {...(id ? { id } : {})} tabIndex={-1} className={styles.group}>
      <RadioGroup
        className={styles.group ?? ''}
        value={value || null}
        onChange={onChange}
        isInvalid={error !== undefined}
        isRequired={isRequired}
        isReadOnly={isReadOnly}
        validationBehavior="aria"
        {...(name ? { name } : {})}
        {...(describedBy ? { 'aria-describedby': describedBy } : {})}
      >
        <FieldLabel label={label} isRequired={isRequired} help={help} />
        <div className={options.some((o) => o.description) ? styles.described : styles.options}>
          {options.map((o) => (
            <Radio
              key={o.id}
              value={o.id}
              className={styles.option ?? ''}
              {...(o.description ? { 'aria-describedby': `${optionId}-${o.id}` } : {})}
              // "Not answered" chosen is still the app's word for no answer (ChoiceField.module.css).
              data-stand-in={isStandIn(o.label) ? true : undefined}
            >
              <span className={styles.dot} aria-hidden="true" />
              {o.description ? (
                <span className={styles.text}>
                  <span>{o.label}</span>
                  {/* Read as the option's description, not as part of its name. */}
                  <span id={`${optionId}-${o.id}`} className={styles.description} aria-hidden="true">
                    {o.description}
                  </span>
                </span>
              ) : (
                o.label
              )}
            </Radio>
          ))}
        </div>
      </RadioGroup>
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
        <p id={errorId} className={styles.error}>
          {error}
        </p>
      )}
    </div>
  );
}

export const yesNo = [
  { id: 'yes', label: 'Yes' },
  { id: 'no', label: 'No' },
] as const;

/** A yes or no answer as the field shows it: "" while there is none. */
export const yesNoText = (value: boolean | null | undefined) => (value == null ? '' : value ? 'yes' : 'no');
export const yesNoValue = (text: string): boolean | null => (text === 'yes' ? true : text === 'no' ? false : null);
