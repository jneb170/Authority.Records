// The other system's field: chosen from the sample's names where the sample may be opened, typed where it may not (or none is
// stored). A name a mapping already uses and the sample lacks stays in the list, and says so.
import { SelectField, TextField } from '../../components/fields';
import type { SampleField } from './mappingApi';
import { limits } from './matching';

/** Their fields as the opened sample has them; undefined when their names have to be typed. */
export type Theirs = readonly SampleField[] | undefined;

export const examplesOf = (theirs: Theirs, names: readonly string[]): string[] =>
  names.flatMap((n) => theirs?.find((f) => f.name === n)?.examples ?? []);

export const isInSample = (theirs: Theirs, name: string) => !theirs || theirs.some((f) => f.name === name);

export function TheirField({
  label,
  theirs,
  value,
  onChange,
  onLeftEmpty,
  noneLabel = 'Not chosen',
  isDisabled,
  id,
  error,
}: {
  label: string;
  theirs: Theirs;
  value: string;
  onChange: (name: string) => void;
  /** A typed name was left empty. */
  onLeftEmpty?: () => void;
  noneLabel?: string | undefined;
  isDisabled?: boolean;
  id?: string;
  error?: string | undefined;
}) {
  if (!theirs)
    return (
      <TextField
        id={id}
        label={label}
        value={value}
        onChange={onChange}
        // A space left at the end would name another field, and nothing would show why it reads nothing.
        onBlur={() => {
          const name = value.trim();
          if (!name && onLeftEmpty) onLeftEmpty();
          else if (name !== value) onChange(name);
        }}
        maxLength={limits.fieldName}
        autoCapitalize="none"
        spellCheck={false}
        isDisabled={isDisabled}
        error={error}
        placeholder="As the other system names it"
      />
    );
  return (
    <SelectField
      id={id}
      label={label}
      options={[
        { id: '', label: noneLabel },
        ...theirs.map((f) => ({ id: f.name, label: f.name })),
        ...(value && !isInSample(theirs, value) ? [{ id: value, label: `${value} (not in the sample)` }] : []),
      ]}
      selectedKey={value}
      onSelectionChange={onChange}
      isDisabled={isDisabled}
      error={error}
    />
  );
}
