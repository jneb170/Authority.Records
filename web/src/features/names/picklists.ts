// Picklist options and labels for the Names screens. Options come from the agency's active list
// (GET /api/v1/picklists/{type}). A stored value's label never does: names are shared by every agency in the
// jurisdiction, so a name may hold another agency's item or one since made inactive, which that list leaves out.
// Labels are read by id (GET /api/v1/picklist-items).
import { useQuery } from '@tanstack/react-query';
import { picklistLabelsQuery, picklistQuery } from './api';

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

/** What a stored value shows when no picklist item in the jurisdiction has its id. */
export const unlistedLabel = 'Unknown value';

/** What a stored value shows when the labels could not be read at all. */
export const unreadLabel = 'Could not load this value';

/**
 * Labels for the stored picklist values of one record. A value is never blank and never hidden: a value whose label
 * is unknown or could not be read says so.
 */
export function usePicklistLabels(values: { type: string; id: string | null | undefined }[]) {
  const ids = [...new Set(values.map((v) => v.id).filter((id): id is string => Boolean(id)))].sort();
  const { data, isError, isPending } = useQuery(picklistLabelsQuery(ids));
  const read: PicklistRead = { labels: data, isError, isPending: ids.length > 0 && isPending };
  return (_type: string, id: string | null | undefined) => labelFor(read, id);
}

export interface PicklistRead {
  labels: Record<string, string> | undefined;
  isError: boolean;
  isPending: boolean;
}

/** One stored value's label from the read of the labels: never blank, never claiming more than is known. */
export function labelFor(read: PicklistRead | undefined, id: string | null | undefined): string | undefined {
  if (!id) return undefined;
  // Labels that could not be read say so, rather than claiming the value is unknown.
  if (read?.isError) return unreadLabel;
  if (!read?.labels) return read?.isPending ? '…' : unreadLabel;
  return read.labels[id] ?? unlistedLabel;
}
