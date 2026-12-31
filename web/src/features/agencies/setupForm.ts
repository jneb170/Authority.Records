// The setup wizard's form: its steps, what can be checked without the server, the request body, and the previews.
// The server is the authority (SetUpAgencyValidator and the settings catalog's checks for the chosen state); each
// rule here names what it mirrors.
import type { FieldPath } from 'react-hook-form';
import { z } from 'zod';
import { serverFieldKey } from '../../components/form';
import { toLocalInput } from '../../time/zonedTime';
import { limits, looksLikeEmail } from '../users/userForm';
import { limits as structureLimits } from '../admin/structureForms';
import type { SetUpAgencyRequest, SetupDefaults, SetupField, SetupRegionValue, SetupRole, SetupUnit } from './api';

/** The form's id, which its fields' ids start with. */
export const formId = 'agency-setup';

/** RoleNames.Admin: the role the first administrator always has (FirstAdministratorValidator). */
export const adminRole = 'Admin';

/** Mirrors IncidentNumFormatter.Problem (Modules.Records.Domain), so a format is refused before the last step. */
export function numberFormatProblem(template: string): string | undefined {
  if (!template.trim()) return 'Enter a format, for example yyyy-xxxxxx.';
  if (template.length > 50) return 'A format can be at most 50 characters.'; // IncidentNumFormatter.MaxTemplateLength
  const runs = template.match(/x+/gi)?.length ?? 0;
  if (runs === 0) return 'A format needs a run of x for the sequence number, for example yyyy-xxxxxx.';
  if (runs > 1)
    return 'A format can have only one run of x, which becomes the sequence number; any other x (as in TX) would be replaced by digits too.';
  if (!template.includes('yy'))
    return 'A format needs the year (yyyy or yy), because the sequence restarts every year and numbers would repeat.';
  return undefined;
}

const numberFormat = z.string().superRefine((value, ctx) => {
  const problem = numberFormatProblem(value);
  if (problem) ctx.addIssue({ code: 'custom', message: problem });
});

const agencySchema = z.object({
  // SetUpAgencyValidator: required, SetUpAgencyCommand.MaxNameLength.
  name: z.string().trim().min(1, 'Give the agency a name.').max(200, 'The name can be at most 200 characters.'),
  // SetUpAgencyValidator: required, MaxCodeLength, letters, digits and hyphens (stored upper-case, unique).
  code: z
    .string()
    .trim()
    .min(1, 'Give the agency a short code, for example MPD.')
    .max(20, 'The code can be at most 20 characters.')
    .regex(/^[A-Za-z0-9-]*$/, 'The agency code holds letters, digits and hyphens only.'),
  // Required settings (AgencyState, TimeZoneId); the catalog checks the values themselves.
  state: z.string().min(1, 'Choose the state.'),
  timeZoneId: z.string().trim().min(1, 'Choose the time zone.'),
  timeDisplayFormat: z.string().min(1, 'Choose the clock.'),
  incidentFormat: numberFormat,
  arrestFormat: numberFormat,
  citationFormat: numberFormat,
});

/** AgencyRoleNames.MinNameLength, AgencyRole.DisplayNameMaxLength; AgencySetupStructure.MaxUnits. */
export const roleNameLimits = { min: 2, max: 60 } as const;
export const maxUnits = 50;

/** A default role as the agency starts with it: `role` its key and `standardName` its name in every agency, neither asked here. */
const roleRowSchema = z.object({
  role: z.string(),
  standardName: z.string(),
  /** The agency's name for it; blank keeps the standard one. */
  name: z.string().trim(),
  /** The agency starts without it: the role is retired, and the Roles page can bring it back. */
  retired: z.boolean(),
});

const unitRowSchema = z.object({ name: z.string().trim(), code: z.string().trim() });

export type RoleRow = z.infer<typeof roleRowSchema>;
export type UnitRow = z.infer<typeof unitRowSchema>;

export const blankUnit: UnitRow = { name: '', code: '' };
const isBlankUnit = (unit: UnitRow) => !unit.name.trim() && !unit.code.trim();
/** The units that will be added: a row nothing was typed in is none. */
export const givenUnits = (units: readonly UnitRow[]) => units.filter((unit) => !isBlankUnit(unit));

/** A unit as one reads it: with its code, unless that only says the name again ("PropertyCrimes"). */
export function unitText({ name, code }: UnitRow): string {
  const letters = (text: string) => text.toLowerCase().replace(/[^\p{L}\p{N}]/gu, '');
  return !code.trim() || letters(code) === letters(name) ? name.trim() : `${name.trim()} (${code.trim()})`;
}

/** The agency's own name for the role, or undefined where it keeps the standard one (AgencySetupStructure.NameOf) or starts without it. */
export function ownNameOf(row: RoleRow): string | undefined {
  const name = row.name.trim();
  return name && name !== row.standardName && !row.retired ? name : undefined;
}
/** The role as its people will read it. */
export const roleNameOf = (row: RoleRow) => ownNameOf(row) ?? row.standardName;

const same = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();

/** The roles and units (roadmap 1.3R PR 9): of SetupStructureRules, what one can get wrong by typing. The server checks the rest. */
const structureSchema = z.object({
  agencyRoles: z.array(roleRowSchema).superRefine((rows, ctx) => {
    rows.forEach((row, i) => {
      const name = ownNameOf(row);
      if (!name) return;
      const refuse = (message: string) => ctx.addIssue({ code: 'custom', path: [i, 'name'], message });
      if (name.length < roleNameLimits.min || name.length > roleNameLimits.max)
        refuse(`A role’s name is ${roleNameLimits.min} to ${roleNameLimits.max} characters.`);
      else if (rows.some((other, at) => at !== i && (same(other.standardName, name) || same(other.role, name))))
        refuse(`“${name}” is the name of another standard role. Choose another name.`);
      else if (rows.slice(0, i).some((other) => same(ownNameOf(other) ?? '', name)))
        refuse(`Another role is called “${name}”. Choose another name.`);
    });
  }),
  units: z.array(unitRowSchema).superRefine((rows, ctx) => {
    rows.forEach((row, i) => {
      if (isBlankUnit(row)) return;
      const refuse = (field: keyof UnitRow, message: string) =>
        ctx.addIssue({ code: 'custom', path: [i, field], message });
      const before = rows.slice(0, i);
      if (!row.name) refuse('name', 'Give the unit a name.');
      else if (row.name.length > structureLimits.unitName)
        refuse('name', `A unit’s name is at most ${structureLimits.unitName} characters.`);
      else if (before.some((other) => same(other.name, row.name)))
        refuse('name', `There is already a unit called ${row.name} in the list.`);
      if (row.code.length > structureLimits.unitCode)
        refuse('code', `A unit’s code is at most ${structureLimits.unitCode} characters.`);
      else if (row.code && before.some((other) => same(other.code, row.code)))
        refuse('code', `Another unit in the list has the code ${row.code}.`);
    });
  }),
});

/** The first administrator (roadmap 1.5 PR 9), checked only when their account is asked for: UserAccountInputRules.AddPersonRules. */
const administratorSchema = z
  .object({
    addAdministrator: z.boolean(),
    firstName: z.string().trim(),
    lastName: z.string().trim(),
    email: z.string().trim(),
    /** The roles besides Admin. */
    roles: z.array(z.string()),
  })
  .superRefine((value, ctx) => {
    if (!value.addAdministrator) return;
    const refuse = (field: 'firstName' | 'lastName' | 'email', message: string) =>
      ctx.addIssue({ code: 'custom', path: [field], message });
    if (!value.firstName) refuse('firstName', 'Enter the first name.');
    else if (value.firstName.length > limits.name)
      refuse('firstName', `The first name can be at most ${limits.name} characters.`);
    if (!value.lastName) refuse('lastName', 'Enter the last name.');
    else if (value.lastName.length > limits.name)
      refuse('lastName', `The last name can be at most ${limits.name} characters.`);
    if (!value.email) refuse('email', 'Enter the e-mail address.');
    else if (value.email.length > limits.email)
      refuse('email', `The e-mail address can be at most ${limits.email} characters.`);
    else if (!looksLikeEmail(value.email)) refuse('email', 'Enter a valid e-mail address.');
  });

// An intersection, so what is wrong with the agency never hides what is wrong with its administrator, or the other way round.
export const setupSchema = agencySchema.and(structureSchema).and(administratorSchema);

export type SetupValues = z.infer<typeof setupSchema>;
/** The fields every agency is set up with, each a text or a choice. */
export type AgencyFieldName = keyof z.infer<typeof agencySchema>;
export type SetupFieldName = keyof SetupValues;

/** The settings the wizard asks for, as GET /agencies/setup-defaults names them (AgencySetupField.field). */
export const settingFields = [
  'state',
  'timeZoneId',
  'timeDisplayFormat',
  'incidentFormat',
  'arrestFormat',
  'citationFormat',
] as const satisfies readonly SetupFieldName[];

export const numberFields = ['incidentFormat', 'arrestFormat', 'citationFormat'] as const;

export const steps = [
  { id: 'agency', title: 'Agency', fields: ['name', 'code', 'state'] },
  { id: 'time', title: 'Time and numbering', fields: ['timeZoneId', 'timeDisplayFormat', ...numberFields] },
  { id: 'roles', title: 'Roles', fields: ['agencyRoles'] },
  { id: 'units', title: 'Units', fields: ['units'] },
  {
    id: 'administrator',
    title: 'First administrator',
    fields: ['addAdministrator', 'firstName', 'lastName', 'email', 'roles'],
  },
  { id: 'review', title: 'Review and set up', fields: [] },
] as const satisfies readonly { id: string; title: string; fields: readonly SetupFieldName[] }[];

/** The step a field is asked on. */
export function stepOf(field: SetupFieldName): number {
  return steps.findIndex((s) => (s.fields as readonly SetupFieldName[]).includes(field));
}

/** A setting the wizard asks for, as the server describes it; undefined if the server no longer lists it. */
export function fieldOf(defaults: SetupDefaults, name: SetupFieldName): SetupField | undefined {
  return defaults.fields.find((f) => f.field === name);
}

/** The form's labels: the catalog's titles for the settings. */
export function setupLabels(defaults: SetupDefaults): Record<SetupFieldName, string> {
  const labels: Record<SetupFieldName, string> = {
    name: 'Agency name',
    code: 'Agency code',
    state: 'State',
    timeZoneId: 'Time zone',
    timeDisplayFormat: 'Clock',
    incidentFormat: 'Incident number format',
    arrestFormat: 'Arrest number format',
    citationFormat: 'Citation number format',
    agencyRoles: 'Roles',
    units: 'Units',
    addAdministrator: 'Create their account now',
    firstName: 'First name',
    lastName: 'Last name',
    email: 'E-mail address',
    roles: 'Roles',
  };
  for (const name of settingFields) {
    const title = fieldOf(defaults, name)?.title;
    if (title) labels[name] = title;
  }
  return labels;
}

/** The labels of the fields in the roles' and the units' rows, by their paths, for the error summary. */
export function rowLabels(
  values: Pick<SetupValues, 'agencyRoles' | 'units'>,
): Partial<Record<FieldPath<SetupValues>, string>> {
  const labels: Partial<Record<FieldPath<SetupValues>, string>> = {};
  values.agencyRoles.forEach((row, i) => {
    labels[`agencyRoles.${i}.name`] = roleNameLabel(row);
    labels[`agencyRoles.${i}.retired`] = row.standardName;
  });
  values.units.forEach((_, i) => {
    labels[`units.${i}.name`] = `${unitLabel(i)}, name`;
    labels[`units.${i}.code`] = `${unitLabel(i)}, code`;
  });
  return labels;
}

export const roleNameLabel = (row: Pick<RoleRow, 'standardName'>) => `Name for ${row.standardName}`;
export const unitLabel = (index: number) => `Unit ${index + 1}`;

/** The form starts on the server's defaults: the jurisdiction's state and the catalog's recommended values. */
export function initialValues(defaults: SetupDefaults): SetupValues {
  const value = (name: SetupFieldName) => fieldOf(defaults, name)?.defaultValue ?? '';
  return {
    name: '',
    code: '',
    state: value('state'),
    timeZoneId: value('timeZoneId'),
    timeDisplayFormat: value('timeDisplayFormat'),
    incidentFormat: value('incidentFormat'),
    arrestFormat: value('arrestFormat'),
    citationFormat: value('citationFormat'),
    agencyRoles: defaults.roles.map(({ role, name }) => ({ role, standardName: name, name: '', retired: false })),
    units: [],
    addAdministrator: true,
    firstName: '',
    lastName: '',
    email: '',
    roles: [],
  };
}

/** What the region leaves a new agency to choose about a value it gives it (roadmap 3.11, D7 and D8). */
export function regionValueNote(value: SetupRegionValue): string {
  if (value.regionOnly) return 'one value for the whole region';
  if (value.lock === 'Fixed') return 'locked: the agency can’t choose its own';
  return value.lock === 'Limit' ? 'a limit: the agency may be stricter, never looser' : 'the agency may choose its own';
}

/**
 * What the agency still adds itself: not its units, when it starts with some, nor its first administrator, when setup makes (or
 * made) their account. When it could not, the server has said what to do about them, which may not be to add them (an account can
 * be left that has no role).
 */
export function stillToAdd(
  defaults: SetupDefaults,
  { administrator, units }: { administrator: 'none' | 'made' | 'notCreated'; units: number },
): string[] {
  return defaults.stillToAdd.flatMap((line) => {
    if (line === defaults.unitsStillToAdd && units > 0) return [];
    if (line !== defaults.administratorStillToAdd || administrator === 'none') return [line];
    return administrator === 'made' ? [] : ['The agency’s first administrator: see the message above.'];
  });
}

/**
 * The roles the first administrator can be given besides Admin, by the agency's names for them: not one it starts without (the
 * server refuses it). One ticked before it was left out keeps its tick, for when it is brought back, and is not sent.
 */
export function otherAdministratorRoles(
  defaults: SetupDefaults,
  agencyRoles: readonly RoleRow[],
): { role: string; name: string }[] {
  return defaults.administratorRoles
    .filter((role) => role.name !== adminRole)
    .map((role) => ({ role, row: agencyRoles.find((r) => r.role === role.name) }))
    .filter(({ row }) => !row?.retired)
    .map(({ role, row }) => ({ role: role.name, name: row ? roleNameOf(row) : role.displayName }));
}

/** The roles the first administrator gets, by the names people read, Admin first. */
export function administratorRoleNames(
  defaults: SetupDefaults,
  { agencyRoles, roles }: Pick<SetupValues, 'agencyRoles' | 'roles'>,
): string {
  const admin = agencyRoles.find((r) => r.role === adminRole);
  const others = otherAdministratorRoles(defaults, agencyRoles);
  return [
    admin ? roleNameOf(admin) : adminRole,
    ...roles.flatMap((role) => others.find((r) => r.role === role)?.name ?? []),
  ].join(', ');
}

/** What is sent about the roles, each entry with the row it came from: the server names a refused one by its place in the list sent. */
function sentRoles(values: SetupValues): { row: number; entry: SetupRole }[] {
  const entryOf = (role: RoleRow): SetupRole | undefined => {
    if (role.retired) return { role: role.role, retire: true };
    const name = ownNameOf(role);
    return name ? { role: role.role, name, retire: false } : undefined;
  };
  return values.agencyRoles.flatMap((role, row) => {
    const entry = entryOf(role);
    return entry ? [{ row, entry }] : [];
  });
}

/** What is sent about the units, each with its row. */
function sentUnits(values: SetupValues): { row: number; entry: SetupUnit }[] {
  return values.units.flatMap((unit, row) =>
    isBlankUnit(unit)
      ? []
      : [{ row, entry: { name: unit.name.trim(), ...(unit.code.trim() && { code: unit.code.trim() }) } }],
  );
}

export function toSetUpRequest(values: SetupValues, defaults: SetupDefaults): SetUpAgencyRequest {
  const roles = sentRoles(values).map(({ entry }) => entry);
  const units = sentUnits(values).map(({ entry }) => entry);
  const offered = otherAdministratorRoles(defaults, values.agencyRoles).map(({ role }) => role);
  return {
    name: values.name.trim(),
    code: values.code.trim(),
    state: values.state,
    timeZoneId: values.timeZoneId.trim(),
    timeDisplayFormat: values.timeDisplayFormat,
    incidentFormat: values.incidentFormat.trim(),
    arrestFormat: values.arrestFormat.trim(),
    citationFormat: values.citationFormat.trim(),
    ...(roles.length > 0 && { roles }),
    ...(units.length > 0 && { units }),
    // Left out, not empty, when their account is not asked for: what was typed before the box was cleared is not sent.
    ...(values.addAdministrator && {
      administrator: {
        firstName: values.firstName.trim(),
        lastName: values.lastName.trim(),
        email: values.email.trim(),
        roles: [adminRole, ...values.roles.filter((role) => offered.includes(role))],
      },
    }),
  } satisfies SetUpAgencyRequest;
}

/**
 * The form field a server validation error names, for the values that were sent. Setup refuses a value under the request's field
 * (`Name`, `Code`) or under the setting's key (`AgencyState`, `TimeZoneId`), so both are mapped; the first administrator under
 * `Administrator.Email` and the like, of which `serverFieldKey` gives the last part; and a role or a unit under its place in the
 * list sent (`Roles[2].Name`, `Units[0].Code`), which is another row on the screen where rows before it were not sent.
 */
export function serverFieldFor(
  defaults: SetupDefaults,
  values: SetupValues,
): (serverName: string) => FieldPath<SetupValues> | undefined {
  const map: Record<string, SetupFieldName> = {
    name: 'name',
    code: 'code',
    firstname: 'firstName',
    lastname: 'lastName',
    email: 'email',
    roles: 'roles',
  };
  for (const name of settingFields) {
    map[name.toLowerCase()] = name;
    const key = fieldOf(defaults, name)?.key;
    if (key) map[key.toLowerCase()] = name;
  }
  return (serverName) => {
    const [, list, place, field] = /^(roles|units)(?:\[(\d+)\]\.(\w+))?$/i.exec(serverName) ?? [];
    if (!list) return map[serverFieldKey(serverName)];
    // Never the agency's own name or code, which the last part of these would read as.
    if (list.toLowerCase() === 'units') {
      const row = sentUnits(values)[Number(place)]?.row;
      return row === undefined ? undefined : `units.${row}.${field?.toLowerCase() === 'code' ? 'code' : 'name'}`;
    }
    const row = sentRoles(values)[Number(place)]?.row;
    return row === undefined ? undefined : `agencyRoles.${row}.${field?.toLowerCase() === 'name' ? 'name' : 'retired'}`;
  };
}

/** The first number a format writes now: as IncidentNumFormatter.Format with sequence 1, on the date in the agency's zone (UTC while no known one is chosen). */
export function previewNumber(template: string, now: Date, zone: string): string {
  const [year = '', month = '', day = ''] = toLocalInput(now.getTime(), isKnownZone(zone) ? zone : 'UTC')
    .slice(0, 10)
    .split('-');
  return template
    .replace(/yyyy/g, year)
    .replace(/yy/g, year.slice(-2))
    .replace(/mm/g, month)
    .replace(/dd/g, day)
    .replace(/x+/gi, (run) => '1'.padStart(run.length, '0'));
}

/** Whether this browser can show times in a zone. The server decides whether it is one; this only shapes the preview. */
export function isKnownZone(zone: string): boolean {
  try {
    new Intl.DateTimeFormat('en-US', { timeZone: zone });
    return true;
  } catch {
    return false;
  }
}

/**
 * A server refusal without the setting's title it opens with (SettingDefinition.Titled: "Time zone must be…",
 * "Incident number format: a format…"), since the field's label and the error summary name the setting already.
 */
export function withoutTitle(message: string, title: string): string {
  if (message.startsWith(`${title}:`)) {
    const rest = message.slice(title.length + 1).trim();
    return rest.charAt(0).toUpperCase() + rest.slice(1);
  }
  if (message.startsWith(`${title} `)) return `It${message.slice(title.length)}`;
  return message;
}
