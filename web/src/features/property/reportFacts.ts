// What an incident says about an item of property (the report's facts, D16): the form's values, the checks that need
// no server, and the request bodies. Rules: ReportPropertyFactsInputValidator and PropertyInvolvement.Validate
// (Modules.Records.Application/Involvements/, Modules.Records.Domain/Entities/PropertyInvolvement.cs), and the date
// rules of PropertyReportRules.EnsureDateAsync. The server checks the rest (drug codes, the report's status).
import { z } from 'zod';
import {
  LossTypes,
  PropertyCodes,
  type LinkPropertyRequest,
  type ReportProperty,
  type ReportPropertyFacts,
} from './api';

/** PropertyInvolvement's limits. */
export const factLimits = {
  quantityMax: 999_999,
  valueMax: 999_999_999,
  remarks: 2000,
  drugLines: 20,
  drugQuantityMax: 999_999_999.999,
} as const;

export interface DrugLineValues {
  drugTypeId: string;
  quantity: string;
  measurementId: string;
}

export interface FactsFormValues {
  quantity: string;
  value: string;
  isValueUnknown: boolean;
  valueSourceId: string;
  locationId: string | null;
  ownerNameId: string | null;
  remarks: string;
  drugLines: DrugLineValues[];
}

/** A new entry: the item, its role and date, and the facts. */
export interface LinkFormValues extends FactsFormValues {
  roleId: string;
  involvedOn: string;
}

const whole = (max: number, message: string) =>
  z
    .string()
    .trim()
    .refine((v) => v === '' || (/^\d+$/.test(v) && Number(v) <= max), message);

const drugLine = z.object({
  drugTypeId: z.string().min(1, 'Choose the drug type.'),
  // Above 0, at most three decimals; empty only when the measurement is "not reported" (XX), which the server checks.
  quantity: z
    .string()
    .trim()
    .refine(
      (v) => v === '' || (/^\d{1,9}(\.\d{1,3})?$/.test(v) && Number(v) > 0 && Number(v) <= factLimits.drugQuantityMax),
      'The drug quantity is a number above 0 with at most three decimals.',
    ),
  measurementId: z.string().min(1, 'Choose the measurement.'),
});

const factsShape = {
  quantity: whole(
    factLimits.quantityMax,
    `The quantity is a whole number from 1 to ${factLimits.quantityMax.toLocaleString('en-US')}.`,
  ).refine(
    (v) => v === '' || Number(v) >= 1,
    `The quantity is a whole number from 1 to ${factLimits.quantityMax.toLocaleString('en-US')}.`,
  ),
  // Total value in whole dollars (DE 16).
  value: z
    .string()
    .trim()
    .refine(
      (v) => v === '' || (/^\d+$/.test(v.replace(/,/g, '')) && Number(v.replace(/,/g, '')) <= factLimits.valueMax),
      `The value is whole dollars from 0 to ${factLimits.valueMax.toLocaleString('en-US')}.`,
    ),
  isValueUnknown: z.boolean(),
  valueSourceId: z.string(),
  locationId: z.string().nullable(),
  ownerNameId: z.string().nullable(),
  remarks: z.string().max(factLimits.remarks, `The remarks cannot be longer than ${factLimits.remarks} characters.`),
  // Checked in factsRules, and only for drugs (10): drug lines are not shown, nor sent, for any other item.
  drugLines: z.array(z.object({ drugTypeId: z.string(), quantity: z.string(), measurementId: z.string() })),
};

/** The rules across fields: a value or unknown, not both; drug lines only for drugs, each one complete. */
const factsRules = (
  v: { value: string; isValueUnknown: boolean; drugLines: DrugLineValues[] },
  ctx: z.RefinementCtx,
  isDrugs: boolean,
) => {
  if (v.isValueUnknown && v.value.trim() !== '')
    ctx.addIssue({ code: 'custom', path: ['value'], message: 'Give a value or say it is unknown, not both.' });
  if (!isDrugs) return;
  if (v.drugLines.length > factLimits.drugLines)
    ctx.addIssue({ code: 'custom', path: ['drugLines'], message: `At most ${factLimits.drugLines} drug lines.` });
  v.drugLines.forEach((line, i) => {
    const r = drugLine.safeParse(line);
    if (!r.success)
      for (const issue of r.error.issues)
        ctx.addIssue({ code: 'custom', path: ['drugLines', i, ...issue.path], message: issue.message });
  });
};

/** The facts form; `isDrugs` when the item is described as drugs (10), the only items with drug lines. */
export const factsFormSchema = (isDrugs: boolean) =>
  z.object(factsShape).superRefine((v, ctx) => factsRules(v, ctx, isDrugs));

/**
 * The link form. `today` is the agency's date (never after it); `incidentDate` the incident's local date when it has
 * one (never before it); `isRecovered` tells whether the chosen role is Recovered, whose date is required (DE 17);
 * `isDrugs` whether the chosen item is drugs (10).
 */
export function linkFormSchema(
  today: string,
  incidentDate: string | undefined,
  isRecovered: (roleId: string) => boolean,
  isDrugs: boolean,
) {
  return z
    .object({
      ...factsShape,
      roleId: z.string().min(1, 'Choose the role the item has on this report.'),
      involvedOn: z.string(),
    })
    .superRefine((v, ctx) => {
      factsRules(v, ctx, isDrugs);
      dateIssues(v.involvedOn, v.roleId, today, incidentDate, isRecovered).forEach((message) =>
        ctx.addIssue({ code: 'custom', path: ['involvedOn'], message }),
      );
    });
}

/** The date rules (PropertyReportRules.EnsureDateAsync), as messages. */
export function dateIssues(
  involvedOn: string,
  roleId: string,
  today: string,
  incidentDate: string | undefined,
  isRecovered: (roleId: string) => boolean,
): string[] {
  if (involvedOn === '') return roleId && isRecovered(roleId) ? ['Enter the date the item was recovered.'] : [];
  if (involvedOn > today) return ['The date cannot be after today.'];
  if (incidentDate && involvedOn < incidentDate) return ['The date cannot be before the incident.'];
  return [];
}

export const factsLabels: Record<keyof LinkFormValues, string> = {
  roleId: 'Role on this report',
  involvedOn: 'Date',
  quantity: 'Quantity',
  value: 'Total value (whole dollars)',
  isValueUnknown: 'Value unknown',
  valueSourceId: 'Whose estimate',
  locationId: 'Where recovered, found or seized',
  ownerNameId: 'Owner',
  remarks: 'Remarks',
  drugLines: 'Drug lines',
};

/**
 * The form field a server validation error names (`Facts.Value` → `value`). An error about a drug line
 * (`Facts.DrugLines[0].Quantity`, `DrugLines.Count`) goes on the drug lines, not on the field of the same last name.
 */
export function factsServerField(serverName: string): keyof LinkFormValues | undefined {
  if (/druglines/i.test(serverName)) return 'drugLines';
  const last = (serverName.split('.').pop() ?? serverName).toLowerCase();
  return factsServerFields[last];
}

const factsServerFields: Record<string, keyof LinkFormValues> = {
  roleid: 'roleId',
  involvedon: 'involvedOn',
  quantity: 'quantity',
  value: 'value',
  isvalueunknown: 'isValueUnknown',
  valuesourceid: 'valueSourceId',
  locationid: 'locationId',
  ownernameid: 'ownerNameId',
  remarks: 'remarks',
};

export function emptyFacts(): FactsFormValues {
  return {
    quantity: '',
    value: '',
    isValueUnknown: false,
    valueSourceId: '',
    locationId: null,
    ownerNameId: null,
    remarks: '',
    drugLines: [],
  };
}

/**
 * The facts as a form opened on them, with what the screen withheld (roadmap 1.27 follow-up): the form sends the incident
 * version of a read whose entry is still this, so the report's own save meanwhile does not refuse it, while a withdrawn
 * victim pseudonym, which shows the remarks and the owner in full, does.
 */
export function factsSnapshot(entry: ReportProperty): string {
  return JSON.stringify([factsOf(entry), entry.ownerWithheld ?? false, entry.remarksWithheld ?? false]);
}

/** The facts form for an entry as the incident has it. */
export function factsOf(entry: ReportProperty): FactsFormValues {
  return {
    quantity: entry.quantity == null ? '' : String(entry.quantity),
    value: entry.value == null ? '' : String(entry.value),
    isValueUnknown: entry.isValueUnknown,
    valueSourceId: entry.valueSourceId ?? '',
    locationId: entry.locationId ?? null,
    ownerNameId: entry.ownerNameId ?? null,
    remarks: entry.remarks ?? '',
    drugLines: entry.drugLines.map((l) => ({
      drugTypeId: l.drugTypeId,
      quantity: l.quantity == null ? '' : String(l.quantity),
      measurementId: l.measurementId,
    })),
  };
}

/**
 * The facts as the API takes them. A save replaces every fact, drug lines included, so every one is named. Drug lines
 * go only for an item described as drugs (10): the server refuses them on anything else.
 * @param ownerWithheld The entry came without its owner, whom the save keeps.
 */
export function toFacts(
  v: FactsFormValues,
  propertyDescriptionCode: string,
  ownerWithheld = false,
): ReportPropertyFacts {
  const intOrNull = (s: string) => (s.trim() === '' ? null : Number(s.trim().replace(/,/g, '')));
  return {
    quantity: intOrNull(v.quantity),
    value: v.isValueUnknown ? null : intOrNull(v.value),
    isValueUnknown: v.isValueUnknown,
    valueSourceId: v.valueSourceId || null,
    locationId: v.locationId || null,
    ownerNameId: v.ownerNameId || null,
    ownerWithheld,
    remarks: v.remarks.trim() === '' ? null : v.remarks,
    drugLines:
      propertyDescriptionCode === PropertyCodes.drugs
        ? v.drugLines.map((l) => ({
            drugTypeId: l.drugTypeId,
            quantity: l.quantity.trim() === '' ? null : Number(l.quantity.trim()),
            measurementId: l.measurementId,
          }))
        : [],
  } satisfies Required<ReportPropertyFacts>;
}

export function toLinkRequest(itemId: string, v: LinkFormValues, propertyDescriptionCode: string): LinkPropertyRequest {
  return {
    propertyItemId: itemId,
    roleId: v.roleId,
    involvedOn: v.involvedOn || null,
    facts: toFacts(v, propertyDescriptionCode),
  } satisfies Required<LinkPropertyRequest>;
}

/** Today's date in the agency's zone, as YYYY-MM-DD. */
export function todayIn(timeZone: string, now: number = Date.now()): string {
  // en-CA formats as YYYY-MM-DD.
  return new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(now);
}

/** The calendar date of an entry's date (the API writes it as midnight, "2026-11-20T00:00:00"). */
export function calendarDate(value: string | null | undefined): string {
  return value ? value.slice(0, 10) : '';
}

/** Whether a role (by its picklist value) is the NIBRS Recovered loss type. */
export const isRecoveredValue = (value: string | null | undefined) => value === LossTypes.recovered;

/** A dollar value as the screens show it: "$1,200", or "Unknown", or undefined when not recorded. */
export function formatValue(entry: Pick<ReportProperty, 'value' | 'isValueUnknown'>): string | undefined {
  if (entry.isValueUnknown) return 'Unknown';
  if (entry.value == null) return undefined;
  return `$${entry.value.toLocaleString('en-US')}`;
}

/** What the error summary calls one drug line's field. */
const drugFieldLabels: Record<keyof DrugLineValues, string> = {
  drugTypeId: 'type',
  quantity: 'quantity',
  measurementId: 'measurement',
};

/**
 * The form's errors as the error summary lists them: the fields' own, and each drug line's field by its path
 * (`drugLines.0.drugTypeId`, the id DrugLine gives its control), so a failed submit with an incomplete drug line is
 * announced and links to the field to fix. Labels say which drug ("Drug 1: type").
 */
export function summaryOfFactsErrors(errors: Record<string, unknown>): {
  errors: Record<string, { message: string }>;
  labels: Record<string, string>;
} {
  const flat: Record<string, { message: string }> = {};
  const labels: Record<string, string> = { ...factsLabels };
  const messageOf = (e: unknown) =>
    e && typeof e === 'object' && 'message' in e && typeof e.message === 'string' && e.message ? e.message : undefined;
  for (const [name, error] of Object.entries(errors)) {
    if (name !== 'drugLines') {
      const message = messageOf(error);
      if (message) flat[name] = { message };
      continue;
    }
    // The list's own error (too many lines), then each line's fields.
    const listMessage = messageOf(error) ?? messageOf((error as { root?: unknown } | undefined)?.root);
    if (listMessage) flat.drugLines = { message: listMessage };
    if (Array.isArray(error))
      error.forEach((line: unknown, i) => {
        if (!line || typeof line !== 'object') return;
        for (const field of Object.keys(drugFieldLabels) as (keyof DrugLineValues)[]) {
          const message = messageOf((line as Record<string, unknown>)[field]);
          if (!message) continue;
          const path = `drugLines.${i}.${field}`;
          flat[path] = { message };
          labels[path] = `Drug ${i + 1}: ${drugFieldLabels[field]}`;
        }
      });
  }
  return { errors: flat, labels };
}
