// The setup wizard's form: its steps, what can be checked without the server, the request body, and the previews.
// The server is the authority (SetUpAgencyValidator and the settings catalog's checks for the chosen state); each
// rule here names what it mirrors.
import { z } from 'zod';
import type { SetUpAgencyRequest, SetupDefaults, SetupField, SetupRegionValue } from './api';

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

export const setupSchema = z.object({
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

export type SetupValues = z.infer<typeof setupSchema>;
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
  };
}

/** What the region leaves a new agency to choose about a value it gives it (roadmap 3.11, D7 and D8). */
export function regionValueNote(value: SetupRegionValue): string {
  if (value.regionOnly) return 'one value for the whole region';
  if (value.lock === 'Fixed') return 'locked: the agency can’t choose its own';
  return value.lock === 'Limit' ? 'a limit: the agency may be stricter, never looser' : 'the agency may choose its own';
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
  } satisfies SetUpAgencyRequest;
}

/**
 * The form field a server validation error names. Setup refuses a value under the request's field (`Name`, `Code`)
 * or under the setting's key (`AgencyState`, `TimeZoneId`), so both are mapped.
 */
export function serverFieldFor(defaults: SetupDefaults): (serverKey: string) => SetupFieldName | undefined {
  const map: Record<string, SetupFieldName> = { name: 'name', code: 'code' };
  for (const name of settingFields) {
    map[name.toLowerCase()] = name;
    const key = fieldOf(defaults, name)?.key;
    if (key) map[key.toLowerCase()] = name;
  }
  return (serverKey) => map[serverKey];
}

/** The first number a format writes on a day: as IncidentNumFormatter.Format with sequence 1, on the UTC date. */
export function previewNumber(template: string, now: Date): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  const year = now.getUTCFullYear();
  return template
    .replace(/yyyy/g, String(year).padStart(4, '0'))
    .replace(/yy/g, pad(year % 100))
    .replace(/mm/g, pad(now.getUTCMonth() + 1))
    .replace(/dd/g, pad(now.getUTCDate()))
    .replace(/x+/gi, (run) => '1'.padStart(run.length, '0'));
}

/** Common names for the zones the server suggests; any other IANA zone is shown by its id. */
const zoneNames: Record<string, string> = {
  'America/New_York': 'Eastern',
  'America/Chicago': 'Central',
  'America/Denver': 'Mountain',
  'America/Phoenix': 'Arizona (no daylight saving)',
  'America/Los_Angeles': 'Pacific',
  'America/Anchorage': 'Alaska',
  'Pacific/Honolulu': 'Hawaii',
  'America/Puerto_Rico': 'Atlantic (Puerto Rico, US Virgin Islands)',
  'Pacific/Guam': 'Chamorro (Guam, Northern Mariana Islands)',
  'Pacific/Pago_Pago': 'Samoa',
};

export const zoneLabel = (zone: string) => (zoneNames[zone] ? `${zoneNames[zone]} (${zone})` : zone);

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
