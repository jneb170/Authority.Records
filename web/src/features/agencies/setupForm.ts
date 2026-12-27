// The setup wizard's form: its steps, what can be checked without the server, the request body, and the previews.
// The server is the authority (SetUpAgencyValidator and the settings catalog's checks for the chosen state); each
// rule here names what it mirrors.
import { z } from 'zod';
import { toLocalInput } from '../../time/zonedTime';
import { limits, looksLikeEmail } from '../users/userForm';
import type { SetUpAgencyRequest, SetupDefaults, SetupField, SetupRegionValue } from './api';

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
export const setupSchema = agencySchema.and(administratorSchema);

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
 * What the agency still adds itself: not its first administrator, when setup makes (or made) their account. When it could not,
 * the server has said what to do about them, which may not be to add them (an account can be left that has no role).
 */
export function stillToAdd(defaults: SetupDefaults, administrator: 'none' | 'made' | 'notCreated'): string[] {
  if (administrator === 'none') return defaults.stillToAdd;
  return defaults.stillToAdd.flatMap((line) => {
    if (line !== defaults.administratorStillToAdd) return [line];
    return administrator === 'made' ? [] : ['The agency’s first administrator: see the message above.'];
  });
}

/** The roles the first administrator gets, by the names people read, Admin first. */
export function administratorRoleNames(defaults: SetupDefaults, roles: readonly string[]): string {
  return [adminRole, ...roles]
    .map((role) => defaults.administratorRoles.find((r) => r.name === role)?.displayName ?? role)
    .join(', ');
}

export function toSetUpRequest(values: SetupValues): SetUpAgencyRequest {
  return {
    name: values.name.trim(),
    code: values.code.trim(),
    state: values.state,
    timeZoneId: values.timeZoneId.trim(),
    timeDisplayFormat: values.timeDisplayFormat,
    incidentFormat: values.incidentFormat.trim(),
    arrestFormat: values.arrestFormat.trim(),
    citationFormat: values.citationFormat.trim(),
    // Left out, not empty, when their account is not asked for: what was typed before the box was cleared is not sent.
    ...(values.addAdministrator && {
      administrator: {
        firstName: values.firstName.trim(),
        lastName: values.lastName.trim(),
        email: values.email.trim(),
        roles: [adminRole, ...values.roles],
      },
    }),
  } satisfies SetUpAgencyRequest;
}

/**
 * The form field a server validation error names. Setup refuses a value under the request's field (`Name`, `Code`)
 * or under the setting's key (`AgencyState`, `TimeZoneId`), so both are mapped, and the first administrator under
 * `Administrator.Email` and the like, of which `serverFieldKey` gives the last part.
 */
export function serverFieldFor(defaults: SetupDefaults): (serverKey: string) => SetupFieldName | undefined {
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
  return (serverKey) => map[serverKey];
}

/** The first number a format writes now: as IncidentNumFormatter.Format with sequence 1, on the date in the agency's zone (UTC while no known one is chosen). */
export function previewNumber(template: string, now: Date, zone: string): string {
  const [year = '', month = '', day = ''] = toLocalInput(now.getTime(), isKnownZone(zone) ? zone : 'UTC').slice(0, 10).split('-');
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
