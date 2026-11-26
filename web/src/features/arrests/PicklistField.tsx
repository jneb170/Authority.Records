// A picklist item bound to the arrest form. Editing: a select with "Not set" first. Reading: the item's label in a
// read-only text field, so the value stays in the tab order and selectable (frontend-conventions, "Forms").
// The API lists the user's agency's active items only (GET /api/v1/picklists/{type}); an arrest's snapshot can hold
// a retired item or, copied from a shared name, another agency's. A stored value's label is read by id
// (GET /api/v1/picklist-items) and the value stays an option, so a save sends it back unchanged unless the user
// picks another.
import { useQuery } from '@tanstack/react-query';
import { useController, type Control, type FieldPath, type FieldValues } from 'react-hook-form';
import { fieldId } from '../../components/form';
import { SelectField, TextField } from '../../components/fields';
import { picklistLabelsQuery, picklistQuery } from './api';

/** What a stored value shows when no picklist item in the jurisdiction has its id. */
export const unlistedLabel = 'Unknown value';

/** The options for a picklist select: "Not set", the active items, and the loaded item if it is not among them. */
export function picklistOptions(
  items: { id: string; label: string }[] | undefined,
  loadedId: string,
  loadedLabel: string | undefined,
) {
  const options = [{ id: '', label: 'Not set' }, ...(items ?? []).map((i) => ({ id: i.id, label: i.label }))];
  if (loadedId && !options.some((o) => o.id === loadedId))
    options.push({ id: loadedId, label: loadedLabel ? `${loadedLabel} (not in your agency's list)` : '…' });
  return options;
}

/** The label of one stored value: from the active list, else from the labels read by id; "—" when not set. */
export function picklistLabel(
  items: { id: string; label: string }[] | undefined,
  labels: Record<string, string> | undefined,
  value: string,
  labelsFailed: boolean,
) {
  if (!value) return '—';
  const active = items?.find((i) => i.id === value)?.label;
  if (active) return active;
  if (labels) return labels[value] ?? unlistedLabel;
  return labelsFailed ? 'Could not load this value' : '…';
}

export interface PicklistFieldProps<T extends FieldValues> {
  formId: string;
  control: Control<T>;
  name: FieldPath<T>;
  label: string;
  picklist: string;
  isReadOnly: boolean;
  /** The id the record was loaded with, kept as an option when it is not in the active list. */
  loadedId: string;
  isRequired?: boolean;
  description?: string;
}

export function PicklistField<T extends FieldValues>({
  formId,
  control,
  name,
  label,
  picklist,
  isReadOnly,
  loadedId,
  isRequired,
  description,
}: PicklistFieldProps<T>) {
  const { field, fieldState } = useController({ name, control });
  const { data: items, error } = useQuery(picklistQuery(picklist));
  const value = (field.value as string | undefined) ?? '';
  const ids = [value, loadedId].filter(Boolean).sort();
  const labels = useQuery(picklistLabelsQuery([...new Set(ids)]));
  const id = fieldId(formId, name);
  // Without picklist.read (a 403) the value cannot be named or changed here; the save sends it back as loaded.
  if (error) return <TextField id={id} label={label} value={value ? 'Not available' : '—'} isReadOnly />;
  if (isReadOnly)
    return (
      <TextField
        id={id}
        label={label}
        value={picklistLabel(items, labels.data, value, labels.isError)}
        isReadOnly
        description={description}
      />
    );
  return (
    <SelectField
      id={id}
      label={label}
      isRequired={isRequired}
      description={description}
      options={picklistOptions(items, loadedId, labels.data?.[loadedId])}
      selectedKey={value}
      onSelectionChange={(key) => {
        field.onChange(key);
        field.onBlur();
      }}
      error={fieldState.error?.message}
    />
  );
}
