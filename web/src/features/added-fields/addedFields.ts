// What the Added fields page says of a field, and what its form sends (roadmap 4.11, D2). The server is the authority on every rule.
import type { AddedField, AddedFieldKind, AddedFieldRole, SaveAddedFieldRequest } from './api';

/** The longest name and line of help the server takes. */
export const addedFieldLimits = { name: 60, help: 200 } as const;

/** The kinds of answer, in the order they are offered. */
export const kinds: readonly { id: AddedFieldKind; label: string; hint: string }[] = [
  { id: 'YesNo', label: 'Yes or no', hint: 'Yes, no, or not answered.' },
  { id: 'Number', label: 'Number', hint: 'Up to 15 digits, with up to 4 after the point.' },
  { id: 'Date', label: 'Date', hint: 'A calendar date, with no time.' },
  { id: 'IpAddress', label: 'IP address', hint: 'An internet address, such as 203.0.113.5.' },
  {
    id: 'ReferenceNumber',
    label: 'Reference number',
    hint: 'Up to 50 letters, digits, dashes, slashes and points, with at least one digit and no spaces.',
  },
];

export const kindLabel = (kind: AddedFieldKind) => kinds.find((k) => k.id === kind)?.label ?? kind;

/** The option for a field about the event; no role's code is spelt so. */
export const theEvent = '-';

/** What the form holds while a field is added or changed. */
export interface FieldDraft {
  name: string;
  help: string;
  /** "" until one is chosen. */
  kind: AddedFieldKind | '';
  /** A role's code, or `theEvent`. */
  about: string;
  locked: boolean;
  restricted: boolean;
  required: boolean;
  prints: boolean;
}

export const draftOf = (field: AddedField | undefined): FieldDraft => ({
  name: field?.name ?? '',
  help: field?.help ?? '',
  kind: field?.kind ?? '',
  about: field?.aboutRole ?? theEvent,
  locked: field?.locked ?? false,
  restricted: field?.restricted ?? false,
  required: field?.required ?? false,
  prints: field?.prints ?? true,
});

export type DraftErrors = Partial<Record<'name' | 'kind', string>>;

/** What can be said before the server is asked: only what is missing. */
export function checkDraft(draft: FieldDraft): DraftErrors {
  const errors: DraftErrors = {};
  if (!draft.name.trim()) errors.name = 'Give the field a name.';
  if (!draft.kind) errors.kind = 'Choose what kind of answer the field takes.';
  return errors;
}

export const toRequest = (
  draft: FieldDraft,
  confirmBuiltInName: boolean,
  edition: number | undefined,
): SaveAddedFieldRequest => ({
  recordType: 'Incident',
  name: draft.name.trim(),
  help: draft.help.trim() || null,
  kind: draft.kind || null,
  aboutRole: draft.about === theEvent ? null : draft.about,
  locked: draft.locked,
  restricted: draft.restricted,
  required: draft.required,
  prints: draft.prints,
  confirmBuiltInName,
  edition: edition ?? null,
});

/** The roles a field can be about, with the one it has where that was switched off since. */
export function roleOptions(roles: readonly AddedFieldRole[], field: AddedField | undefined) {
  const options = roles.map((r) => ({ id: r.code, label: r.name }));
  if (field?.aboutRole && !field.aboutRoleActive && !options.some((o) => o.id === field.aboutRole))
    options.push({ id: field.aboutRole, label: `${field.aboutRoleName ?? field.aboutRole} (switched off)` });
  return options;
}

/** The ids with `id` moved one place up or down; the same list where it cannot go further. */
export function stepped(ids: readonly string[], id: string, by: -1 | 1): string[] {
  const at = ids.indexOf(id);
  const to = at + by;
  if (at < 0 || to < 0 || to >= ids.length) return [...ids];
  const next = [...ids];
  next.splice(at, 1);
  next.splice(to, 0, id);
  return next;
}

type Rules = Pick<FieldDraft, 'locked' | 'restricted' | 'required' | 'prints'>;

/** What a field is, in short, for the list. */
export function factsOf(field: AddedField): string[] {
  const role = field.aboutRoleName ?? field.aboutRole;
  return [
    kindLabel(field.kind),
    role ? `About: ${role}${field.aboutRoleActive ? '' : ' (role switched off)'}` : 'About the event',
    ...(field.locked ? ['Locked'] : []),
    ...(field.restricted ? ['Restricted'] : []),
    ...(field.required ? ['Must be filled in'] : []),
    ...(field.prints ? [] : ['Does not print']),
  ];
}

/** The choices no report keeps to yet (D10, D14, D15): one that is not enforced must not look as if it were. */
export function notYet(rules: Rules): string[] {
  return [
    ...(rules.locked || rules.restricted
      ? [
          'Reports will not show a locked or restricted field until a later release can hold back who changes it and who sees it.',
        ]
      : []),
    ...(rules.required ? ['Reports will not ask for a required field until a later release.'] : []),
    ...(rules.prints ? ['Reports will not print an added field until a later release.'] : []),
  ];
}
