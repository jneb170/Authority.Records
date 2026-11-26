// Picklist options and labels for the Names screens. Options come from the agency's active list
// (GET /api/v1/picklists/{type}). A stored value's label never does: names are shared by every agency in the
// jurisdiction, so a name may hold another agency's item or one since made inactive, which that list leaves out.
// Labels are read by id (labelsFromOptions until GET /api/v1/picklist-items is on master; see the spec, gap 11).
import { useQueries, useQuery } from '@tanstack/react-query';
import { picklistQuery, type PicklistItem } from './api';

export interface Option {
  id: string;
  label: string;
}

/** The agency's active items in one picklist as select options, with "Any" first for a filter. */
export function usePicklistOptions(type: string, anyLabel?: string) {
  const { data, error } = useQuery(picklistQuery(type));
  const options: Option[] = (data ?? []).map((i) => ({ id: i.id, label: i.label }));
  return { options: anyLabel === undefined ? options : [{ id: '', label: anyLabel }, ...options], error };
}

/** What a stored value shows when its label cannot be read (it is not in the user's agency's list). */
export const unlistedLabel = 'Not in your agency’s list';

/** What a stored value shows when its picklist could not be read at all. */
export const unreadLabel = 'Could not load this value';

/**
 * Labels for the stored picklist values of one record, by type. A value that is not among the user's agency's
 * items shows `unlistedLabel`, never an empty field, so a value is never hidden.
 */
export function usePicklistLabels(values: { type: string; id: string | null | undefined }[]) {
  const types = [...new Set(values.filter((v) => v.id).map((v) => v.type))];
  const results = useQueries({ queries: types.map((t) => picklistQuery(t)) });
  const byType = new Map<string, PicklistItem[] | undefined>(types.map((t, i) => [t, results[i]?.data]));
  const failed = new Set(types.filter((_, i) => results[i]?.isError));
  const isLoading = results.some((r) => r.isPending);
  return (type: string, id: string | null | undefined): string | undefined => {
    if (!id) return undefined;
    // A list that could not be read says so, rather than claiming the value is not in it.
    if (failed.has(type)) return unreadLabel;
    const items = byType.get(type);
    if (!items) return isLoading ? '…' : unlistedLabel;
    return items.find((i) => i.id === id)?.label ?? unlistedLabel;
  };
}
