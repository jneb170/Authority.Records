// A picklist item bound to the location form. Editing, a select with "Not set" first; reading, the item's label in a
// read-only text field, so the value stays in the tab order and selectable (frontend-conventions, "Forms").
// The API serves the user's agency's active items only (GET /api/v1/picklists/{type}), while locations are shared by
// the jurisdiction's agencies: an item that is retired, or a sibling agency's, is kept, read as "Not in your agency's
// list" and offered as an option, so a save sends it back unchanged unless the user picks another.
import { useQuery } from '@tanstack/react-query';
import { useController, type Control } from 'react-hook-form';
import { fieldId } from '../../components/form';
import { SelectField, TextField } from '../../components/fields';
import { picklistQuery } from './api';
import type { LocationFormValues } from './locationForm';

type PicklistName = 'preDirectionId' | 'streetTypeId' | 'postDirectionId' | 'stateId' | 'countryId';

/** An id the user's agency's active list does not have: a retired item, or a sibling agency's (locations are shared). */
export const inactiveItemLabel = "Not in your agency's list";

export interface PicklistFieldProps {
  formId: string;
  control: Control<LocationFormValues>;
  name: PicklistName;
  label: string;
  picklist: string;
  isReadOnly: boolean;
  /** The id the record was loaded with, kept as an option when it is no longer active. */
  loadedId: string;
}

/** The options for a picklist select: "Not set", the active items, and the loaded item if it is no longer listed. */
export function picklistOptions(items: { id: string; label: string }[] | undefined, loadedId: string) {
  const options = [{ id: '', label: 'Not set' }, ...(items ?? []).map((i) => ({ id: i.id, label: i.label }))];
  // While the list loads, the loaded id is still an option, so the select does not read as blank.
  if (loadedId && !items) options.push({ id: loadedId, label: '…' });
  else if (loadedId && items && !items.some((i) => i.id === loadedId))
    options.push({ id: loadedId, label: inactiveItemLabel });
  return options;
}

/** The label to read for an item id: the item's label, "Not in your agency's list", or "—" when not set. */
export function picklistLabel(items: { id: string; label: string }[] | undefined, value: string) {
  if (!value) return '—';
  if (!items) return '…';
  return items.find((i) => i.id === value)?.label ?? inactiveItemLabel;
}

export function PicklistField({ formId, control, name, label, picklist, isReadOnly, loadedId }: PicklistFieldProps) {
  const { field, fieldState } = useController({ name, control });
  const { data: items, error } = useQuery(picklistQuery(picklist));
  const id = fieldId(formId, name);
  const value = field.value;
  // Without picklist.read (a 403) the value cannot be named or changed here; the save sends it back as loaded.
  if (error) {
    return <TextField id={id} label={label} value={value ? 'Not available' : '—'} isReadOnly />;
  }
  if (isReadOnly) {
    return <TextField id={id} label={label} value={picklistLabel(items, value)} isReadOnly />;
  }
  return (
    <SelectField
      id={id}
      label={label}
      options={picklistOptions(items, loadedId)}
      selectedKey={value}
      onSelectionChange={(key) => {
        field.onChange(key);
        field.onBlur();
      }}
      error={fieldState.error?.message}
    />
  );
}
