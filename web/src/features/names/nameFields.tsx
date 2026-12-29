// Name form fields bound to React Hook Form, over the shared wrappers in components/fields.tsx.
import { useEffect, useRef, type ReactNode } from 'react';
import { useController, type Control } from 'react-hook-form';
import { Button } from '../../components/Button';
import { CheckboxField, SelectField, TextField, type TextFieldProps } from '../../components/fields';
import { fieldId } from '../../components/form';
import { typedAsName, typedInCapitals, typedInDigits } from '../../components/keyboardKinds';
import type { NameFormValues } from './nameForm';
import { toNameCase } from './nameForm';
import type { Option } from './picklists';
import styles from './names.module.css';

type Name = keyof NameFormValues;

export const formId = 'name';

interface Bound {
  name: Name;
  control: Control<NameFormValues>;
  label: string;
  isReadOnly: boolean;
}

/**
 * A picklist select. A stored value the agency's list does not hold (another agency's item, or one made inactive)
 * stays as an extra option under its label and is sent back unchanged unless the user picks another
 * (Documents/specs/web-names.md, "Picklist selects keep a value they do not list").
 */
export function FormPicklist({
  name,
  control,
  label,
  isReadOnly,
  options,
  storedId,
  storedLabel,
}: Bound & { options: Option[]; storedId?: string | null | undefined; storedLabel?: string | undefined }) {
  const { field, fieldState } = useController({ name, control });
  const value = (field.value as string) ?? '';
  const all = [{ id: '', label: 'None' }, ...options];
  if (storedId && !options.some((o) => o.id === storedId))
    all.push({ id: storedId, label: storedLabel ?? 'Not in your agency’s list' });
  if (isReadOnly)
    return (
      <TextField
        label={label}
        id={fieldId(formId, name)}
        isReadOnly
        value={all.find((o) => o.id === value)?.label ?? ''}
        standIn={value === ''}
      />
    );
  return (
    <SelectField
      id={fieldId(formId, name)}
      label={label}
      options={all}
      selectedKey={value}
      onSelectionChange={(k) => {
        field.onChange(k);
        field.onBlur();
      }}
      error={fieldState.error?.message}
    />
  );
}

export function FormCheckbox({ name, control, label, isReadOnly }: Bound) {
  const { field } = useController({ name, control });
  return (
    <CheckboxField
      id={fieldId(formId, name)}
      label={label}
      isSelected={Boolean(field.value)}
      onChange={field.onChange}
      onBlur={field.onBlur}
      isReadOnly={isReadOnly}
    />
  );
}

/** A text field; with `nameCase`, put in name case when the user leaves it, as the Blazor pages do. */
export function FormText({
  name,
  control,
  nameCase,
  upperCase,
  ...props
}: Bound &
  Omit<TextFieldProps, 'value' | 'onChange' | 'error' | 'id' | 'name'> & { nameCase?: boolean; upperCase?: boolean }) {
  const { field, fieldState } = useController({ name, control });
  const value = (field.value as string) ?? '';
  return (
    <TextField
      {...(upperCase ? typedInCapitals : nameCase ? typedAsName : {})}
      {...props}
      id={fieldId(formId, name)}
      name={name}
      value={value}
      onChange={field.onChange}
      onBlur={() => {
        // Only a value the user changed, as Blazor's @bind-Value:after: tabbing through a stored "DeLeon" keeps it.
        const changed = nameCase ? toNameCase(value) : upperCase ? value.toUpperCase() : value;
        if (changed !== value && !props.isReadOnly && fieldState.isDirty) field.onChange(changed);
        field.onBlur();
      }}
      inputRef={field.ref}
      error={fieldState.error?.message}
    />
  );
}

const ssnReplaceId = `${formId}-ssn-replace`;

/**
 * The SSN. A stored number shows masked, as the API returns it, with Replace; replacing opens an empty field and
 * "Keep current" goes back to the stored one (SsnField.razor). A proposed update's number, copied into the form
 * (ProposedUpdates.tsx), shows masked too, as its proposal answers it, with "Type another" and "Keep current" to put
 * it aside. The full number is never shown once saved, and the browser is told not to remember what is typed.
 */
export function SsnField({
  control,
  isReadOnly,
  masked,
}: {
  control: Control<NameFormValues>;
  isReadOnly: boolean;
  masked: string | null | undefined;
}) {
  const replace = useController({ name: 'ssnReplace', control });
  const ssn = useController({ name: 'ssn', control });
  const proposalId = useController({ name: 'ssnProposalId', control });
  const proposalMasked = useController({ name: 'ssnProposalMasked', control });
  // Replace, Type another and Keep current swap the field for another, so focus follows to the field that takes their
  // place.
  const focusNext = useRef<'input' | 'replace'>(undefined);
  const replacing = Boolean(replace.field.value);
  const proposed = Boolean(proposalId.field.value);
  const state = proposed ? 'proposed' : replacing ? 'replacing' : 'kept';
  useEffect(() => {
    const target = focusNext.current;
    focusNext.current = undefined;
    if (target) document.getElementById(target === 'input' ? fieldId(formId, 'ssn') : ssnReplaceId)?.focus();
  }, [state]);
  const typeAnother = () => {
    focusNext.current = 'input';
    proposalId.field.onChange('');
    proposalMasked.field.onChange('');
    replace.field.onChange(true);
    ssn.field.onChange('');
  };
  if (proposed)
    return (
      <div className={styles.ssn}>
        <TextField
          label="SSN"
          id={fieldId(formId, 'ssn')}
          isReadOnly
          mono
          value={proposalMasked.field.value as string}
          description="From the proposed update."
          error={ssn.fieldState.error?.message}
        />
        {!isReadOnly && <Button onPress={typeAnother}>Type another</Button>}
        {!isReadOnly && masked && (
          <Button
            onPress={() => {
              focusNext.current = 'replace';
              proposalId.field.onChange('');
              proposalMasked.field.onChange('');
              replace.field.onChange(false);
              ssn.field.onChange('');
            }}
          >
            Keep current
          </Button>
        )}
      </div>
    );
  if (isReadOnly || (masked && !replacing))
    return (
      <div className={styles.ssn}>
        {/* Read only after a lapse or a lost lock, a replacement typed before still shows: it is what would be saved. */}
        <TextField
          label="SSN"
          id={fieldId(formId, 'ssn')}
          isReadOnly
          mono
          value={replacing ? (ssn.field.value as string) : (masked ?? '')}
        />
        {!isReadOnly && masked && (
          <Button id={ssnReplaceId} onPress={typeAnother}>
            Replace
          </Button>
        )}
      </div>
    );
  return (
    <div className={styles.ssn}>
      <TextField
        label="SSN"
        id={fieldId(formId, 'ssn')}
        mono
        placeholder="Nine digits"
        {...typedInDigits}
        maxLength={11}
        autoComplete="off"
        value={ssn.field.value as string}
        onChange={ssn.field.onChange}
        onBlur={ssn.field.onBlur}
        inputRef={ssn.field.ref}
        error={ssn.fieldState.error?.message}
        description={masked ? 'Leave empty to remove the stored number.' : undefined}
      />
      {masked && (
        <Button
          onPress={() => {
            focusNext.current = 'replace';
            replace.field.onChange(false);
            ssn.field.onChange('');
          }}
        >
          Keep current
        </Button>
      )}
    </div>
  );
}

/** A titled card of the name screens (a section labelled by its heading). Here, not in nameCards, so the organization
 * parts that nameCards renders can use it without an import cycle. */
export function Card({ id, title, children }: { id: string; title: string; children: ReactNode }) {
  return (
    <section className={styles.card} aria-labelledby={id}>
      <h2 id={id} tabIndex={-1} className={styles.cardTitle}>
        {title}
      </h2>
      {children}
    </section>
  );
}
