// A picklist item bound to the location form. Editing, a select with "Not set" first; reading, the item's label in a
// read-only text field, so the value stays in the tab order and selectable (frontend-conventions, "Forms").
// The API serves the user's agency's active items only (GET /api/v1/picklists/{type}), while locations are shared by
// the jurisdiction's agencies: an item that is retired, or a sibling agency's, is kept and offered as an option, so a
// save sends it back unchanged unless the user picks another. Its label comes from GET /api/v1/picklist-items, which
// names any item in the jurisdiction ("Ave (not in your agency's list)"); without it, "Not in your agency's list".
import { useQuery } from '@tanstack/react-query';
import { useController, type Control } from 'react-hook-form';
import { fieldId } from '../../components/form';
import { SelectField, TextField } from '../../components/fields';
import { picklistLabelsQuery, picklistQuery } from './api';
import type { LocationFormValues } from './locationForm';

type PicklistName =
  | 'preDirectionId'
  | 'streetTypeId'
  | 'postDirectionId'
  | 'crossPreDirectionId'
  | 'crossStreetTypeId'
  | 'crossPostDirectionId'
  | 'stateId'
  | 'countryId';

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

type Labels = Record<string, string> | undefined;

/** An item the agency's list does not have, by its jurisdiction-wide label when known. */
const foreignLabel = (id: string, labels: Labels) =>
  labels?.[id] ? `${labels[id]} (not in your agency's list)` : inactiveItemLabel;

/** The options for a picklist select: "Not set", the active items, and the loaded item if it is no longer listed. */
export function picklistOptions(items: { id: string; label: string }[] | undefined, loadedId: string, labels?: Labels) {
  const options = [{ id: '', label: 'Not set' }, ...(items ?? []).map((i) => ({ id: i.id, label: i.label }))];
  // While the list loads, the loaded id is still an option, so the select does not read as blank.
  if (loadedId && !items) options.push({ id: loadedId, label: '…' });
  else if (loadedId && items && !items.some((i) => i.id === loadedId))
    options.push({ id: loadedId, label: foreignLabel(loadedId, labels) });
  return options;
}

/** The label to read for an item id: the item's label, a jurisdiction label marked as not the agency's, or "—". */
export function picklistLabel(items: { id: string; label: string }[] | undefined, value: string, labels?: Labels) {
  if (!value) return '—';
  if (!items) return '…';
  return items.find((i) => i.id === value)?.label ?? foreignLabel(value, labels);
}

export function PicklistField({ formId, control, name, label, picklist, isReadOnly, loadedId }: PicklistFieldProps) {
  const { field, fieldState } = useController({ name, control });
  const { data: items, error } = useQuery(picklistQuery(picklist));
  const id = fieldId(formId, name);
  const value = field.value;
  // Labels only for the ids the agency's list does not have, once it is known which those are.
  const missing = items ? [value, loadedId].filter((v) => v && !items.some((i) => i.id === v)) : [];
  const { data: labels } = useQuery({ ...picklistLabelsQuery(missing), enabled: missing.length > 0 });
  // Without picklist.read (a 403) the value cannot be named or changed here; the save sends it back as loaded.
  if (error) {
    return <TextField id={id} label={label} value={value ? 'Not available' : '—'} isReadOnly />;
  }
  if (isReadOnly) {
    return <TextField id={id} label={label} value={picklistLabel(items, value, labels)} isReadOnly />;
  }
  return (
    <SelectField
      id={id}
      label={label}
      options={picklistOptions(items, loadedId, labels)}
      selectedKey={value}
      onSelectionChange={(key) => {
        field.onChange(key);
        field.onBlur();
      }}
      error={fieldState.error?.message}
    />
  );
}
