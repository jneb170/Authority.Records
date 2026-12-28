// What a narrative is (post-MVP item 12): one item of the agency's "Narrative Kind" list (a report, an arrest narrative,
// a statement, a follow-up), chosen on the add and edit forms and shown beside the title. Never required and never
// guessed: a narrative written before the list existed has none. The list offers the agency's active items; a narrative
// keeps a kind that was switched off since, which stays in its own select, marked. Who wrote the narrative, and who
// changed it last where that is somebody else, is the server's word (NarrativeWriterDto: a name and a badge number of
// the record's agency, never an e-mail address).
import { useRef } from 'react';
import { useQuery } from '@tanstack/react-query';
import type { AgencySettings } from '../api/agency';
import { picklistQuery } from '../api/lookups';
import type { Narrative } from '../api/narratives';
import { Permissions } from '../auth/permissions';
import { hasPermission, useSession, type CurrentUser } from '../auth/session';
import { useContainHotkeys } from '../layout/containHotkeys';
import { SelectField, TextField } from './fields';

/** PicklistTypes.NarrativeKind. */
export const narrativeKindPicklist = 'NarrativeKind';

/** The values of the supplied items a form starts from or a template names (NarrativeKinds). */
export const narrativeKindValues = {
  report: 'Report',
  arrestNarrative: 'ArrestNarrative',
  followUp: 'FollowUp',
} as const;

export interface NarrativeKindItem {
  id: string;
  label: string;
  value: string;
}

/**
 * The agency's active kinds, for whoever may read picklists; undefined without that permission and until they are read.
 * A failed read offers none: the narrative is written without a kind, and one it has stays as it is.
 */
export function useNarrativeKinds(user: CurrentUser): NarrativeKindItem[] | undefined {
  const mayRead = hasPermission(user, Permissions.picklistRead);
  const { data } = useQuery({ ...picklistQuery(narrativeKindPicklist), enabled: mayRead });
  return mayRead ? data : undefined;
}

/** The active item with this value (as a template or a form's start names a kind), or '' where the agency has none. */
export function kindIdByValue(
  items: readonly NarrativeKindItem[] | undefined,
  value: string | null | undefined,
): string {
  const wanted = value?.trim().toLowerCase();
  if (!wanted) return '';
  return items?.find((i) => i.value.trim().toLowerCase() === wanted)?.id ?? '';
}

/** What the agency the user works in calls the kind a template names by its value; the value itself where its list has no such item or was not read. */
export function useNarrativeKindName(value: string | null | undefined): string | undefined {
  const mayRead = hasPermission(useSession().data, Permissions.picklistRead);
  const { data } = useQuery({ ...picklistQuery(narrativeKindPicklist), enabled: mayRead && Boolean(value) });
  const id = kindIdByValue(data, value);
  return data?.find((i) => i.id === id)?.label ?? value ?? undefined;
}

/** "No kind" first, the active items, and the narrative's own kind when it is no longer among them. */
export function narrativeKindOptions(
  items: readonly NarrativeKindItem[] | undefined,
  stored?: { id: string; label: string | null | undefined },
) {
  const options = [{ id: '', label: 'No kind' }, ...(items ?? []).map((i) => ({ id: i.id, label: i.label }))];
  if (stored?.id && !options.some((o) => o.id === stored.id))
    // Only a list that was read says that it no longer offers the kind.
    options.push({
      id: stored.id,
      label: !stored.label ? 'A kind no longer offered' : items ? `${stored.label} (no longer offered)` : stored.label,
    });
  return options;
}

export interface NarrativeKindFieldProps {
  id: string;
  items: readonly NarrativeKindItem[] | undefined;
  /** The item's id, or '' for none. */
  value: string;
  onChange: (id: string) => void;
  /** The kind the narrative has, kept as a choice when it was switched off since. */
  stored?: { id: string; label: string | null | undefined } | undefined;
  isReadOnly?: boolean | undefined;
  error?: string | undefined;
  hotkeys: AgencySettings['hotkeys'];
  /** The Save hotkey pressed here saves the narrative, as in the fields beside it. */
  onSaveKey: () => void;
}

/**
 * The kind's select. Shown read-only as text, like the fields beside it, while the narrative's lock is not held or the
 * list was not read. The record's Save, Release and New stop here, as they do in the title and the text.
 */
export function NarrativeKindField({
  id,
  items,
  value,
  onChange,
  stored,
  isReadOnly,
  error,
  hotkeys,
  onSaveKey,
}: NarrativeKindFieldProps) {
  const box = useRef<HTMLDivElement>(null);
  useContainHotkeys(box, hotkeys, onSaveKey, true);
  const options = narrativeKindOptions(items, stored);
  return (
    <div ref={box}>
      {isReadOnly ? (
        <TextField
          id={id}
          label="Kind"
          value={options.find((o) => o.id === value)?.label ?? ''}
          isReadOnly
          error={error}
        />
      ) : (
        <SelectField
          id={id}
          label="Kind"
          help="What this narrative is, shown beside its title and on prints. Leave it at No kind when none fits."
          options={options}
          selectedKey={value}
          onSelectionChange={onChange}
          error={error}
        />
      )}
    </div>
  );
}

type Writer = NonNullable<Narrative['writtenBy']>;

/** "R. Morales (4127)": the name with the badge number; "Unknown" for an account with no name on file. */
export function writerName(writer: Writer): string {
  const name = writer.name?.trim() || 'Unknown';
  const badge = writer.badgeNumber?.trim();
  return badge ? `${name} (${badge})` : name;
}

/**
 * The line under a narrative's title: "Written by R. Morales (4127), 24 Dec 2026 14:05", and "changed by …" with the time
 * where somebody else changed it last ("changed" and the time where its writer did). A narrative no person wrote says
 * so. An answer without the writers (an older server) reads as it did: "Written" and the time.
 */
export function writtenLine(
  narrative: Pick<Narrative, 'writtenBy' | 'changedBy'>,
  written: string,
  updated: string | undefined,
): string {
  const by = narrative.writtenBy;
  const first = !by
    ? `Written ${written}`
    : by.automatic
      ? `Written automatically, ${written}`
      : `Written by ${writerName(by)}, ${written}`;
  if (!updated) return first;
  const changer = narrative.changedBy;
  return `${first} · changed ${changer ? `by ${changer.automatic ? 'the system' : writerName(changer)}, ` : ''}${updated}`;
}
