// One field an agency added, as a person filling in a report meets it (roadmap 4.11, D3): the control for its kind, its line of
// help, and why it can't be changed where it can't. The preview on the Added fields page draws it, and the incident's section will
// draw the same one, so what an administrator tries is what an officer gets. It holds what was typed and checks nothing: the server
// reads every kind.
import type { ReactNode } from 'react';
import type { components } from '../api/schema.gen';
import { ChoiceField } from './ChoiceField';
import { TextField } from './fields';

export type AddedFieldKind = components['schemas']['AddedFieldKind'];

export interface AddedFieldInputProps {
  label: string;
  help?: string | null | undefined;
  kind: AddedFieldKind;
  /** The answer as it was typed; "" while there is none. A yes or no is "Yes" or "No", a date "2026-12-24". */
  value: string;
  onChange: (value: string) => void;
  /** False where the reader may see it and not change it; `whyNot` then says why. */
  canChange?: boolean;
  whyNot?: string | undefined;
  isRequired?: boolean;
  error?: string | undefined;
  /** What Enter does in a box, for a field that stands outside the form it would otherwise send. */
  onEnter?: () => void;
}

/** "Not answered" is an answer to choose, since a group of radio buttons has no way back to none. */
const notAnswered = '-';
const yesNoOptions = [
  { id: 'Yes', label: 'Yes' },
  { id: 'No', label: 'No' },
  { id: notAnswered, label: 'Not answered' },
] as const;

export function AddedFieldInput({
  label,
  help,
  kind,
  value,
  onChange,
  canChange = true,
  whyNot,
  isRequired = false,
  error,
  onEnter,
}: AddedFieldInputProps) {
  const lines = [help, canChange ? undefined : whyNot].filter(Boolean);
  const description: ReactNode =
    lines.length > 1 ? (
      <>
        {lines[0]}
        <br />
        {lines[1]}
      </>
    ) : (
      lines[0]
    );
  const shared = { label, description, error, isRequired, isReadOnly: !canChange };

  if (kind === 'YesNo')
    return (
      <ChoiceField
        {...shared}
        options={yesNoOptions}
        value={value || notAnswered}
        onChange={(chosen) => onChange(chosen === notAnswered ? '' : chosen)}
      />
    );
  return (
    <TextField
      {...shared}
      value={value}
      onChange={onChange}
      {...inputs[kind]}
      {...(onEnter && {
        onKeyDown: (e) => {
          if (e.key === 'Enter') {
            e.preventDefault();
            onEnter();
          } else e.continuePropagation();
        },
      })}
    />
  );
}

const typedExactly = { mono: true, spellCheck: false, autoCapitalize: 'none' } as const;
const inputs = {
  Number: { inputMode: 'decimal' },
  Date: { type: 'date' },
  IpAddress: typedExactly,
  ReferenceNumber: typedExactly,
} as const satisfies Record<Exclude<AddedFieldKind, 'YesNo'>, object>;
