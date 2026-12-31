// The incident's three times (post-MVP item 2, "When it happened"; Documents/specs/when-it-happened.md): occurred from,
// occurred to and reported on, each typed on the agency's clock, with its own "which one?" when the clocks went back.
// Shared by Start a report and the editor so both word and order them the same way.
import type { Control, FieldErrors, UseFormSetValue } from 'react-hook-form';
import { FormDateTimeField, fieldId } from '../../components/form';
import { SelectField } from '../../components/fields';
import { resolveLocal } from '../../time/zonedTime';
import { choiceFields, occurredOnChoices, timeFields, type IncidentFormValues, type TimeField } from './incidentForm';

export const timeLabels: Record<TimeField, string> = {
  occurredOn: 'Occurred from',
  occurredTo: 'Occurred to',
  reportedOn: 'Reported on',
};

/** The error summary's names for the times and their which-one answers. */
export const whenLabels = {
  occurredOn: timeLabels.occurredOn,
  occurredOnChoice: 'Which occurrence (occurred from)',
  occurredTo: timeLabels.occurredTo,
  occurredToChoice: 'Which occurrence (occurred to)',
  reportedOn: timeLabels.reportedOn,
  reportedOnChoice: 'Which occurrence (reported on)',
} as const satisfies Partial<Record<keyof IncidentFormValues, string>>;

/**
 * The server's property names for the times (`OccurredOn`, `OccurredOnTimeZoneId`, `When.OccurredTo`,
 * `When.ReportedOn`, `ReportedOn`), as `serverFieldKey` gives them, → the form's fields.
 */
export const whenServerFields = {
  occurredon: 'occurredOn',
  occurredontimezoneid: 'occurredOn',
  occurredto: 'occurredTo',
  reportedon: 'reportedOn',
} as const satisfies Record<string, keyof IncidentFormValues>;

const help: Record<TimeField, string> = {
  occurredOn:
    'When it happened, or when it began if it went on for a while. For something found later, such as a burglary ' +
    'found in the morning, the last time everything was known to be fine. If it is not known, NIBRS reports the ' +
    'date it was reported instead.',
  occurredTo: 'When it ended, or when it was found. Leave it blank when it happened at one time.',
  reportedOn:
    'When the agency was told: the call or the walk-in. A new report starts with the time it was started; change ' +
    'it when the call came in earlier.',
};

export interface WhenFieldsProps {
  formId: string;
  control: Control<IncidentFormValues>;
  values: Pick<IncidentFormValues, TimeField | (typeof choiceFields)[TimeField]>;
  errors: FieldErrors<IncidentFormValues>;
  setValue: UseFormSetValue<IncidentFormValues>;
  zone: string;
  /** The agency's answer for a time the clocks repeat: 'Ask' shows the which-one choice. */
  ambiguousLocalTime: string | undefined;
  isReadOnly?: boolean;
  /** A page's own words for a time ("Last seen fine", "Found"): the field is the same one. */
  labels?: Partial<Record<TimeField, string>> | undefined;
  /** And its own help for one, where the usual words speak of a crime. */
  helps?: Partial<Record<TimeField, string>> | undefined;
}

/** Occurred from, occurred to and reported on, in that order, one under the other. */
export function WhenFields({
  formId,
  control,
  values,
  errors,
  setValue,
  zone,
  ambiguousLocalTime,
  isReadOnly = false,
  labels,
  helps,
}: WhenFieldsProps) {
  return (
    <>
      {timeFields.map((field) => {
        const choice = choiceFields[field];
        const asks =
          values[choice] !== undefined ||
          (ambiguousLocalTime === 'Ask' && resolveLocal(values[field], zone)?.kind === 'ambiguous');
        return (
          <div key={field}>
            <FormDateTimeField
              formId={formId}
              control={control}
              name={field}
              label={labels?.[field] ?? timeLabels[field]}
              timeZone={zone}
              isReadOnly={isReadOnly}
              help={isReadOnly ? undefined : (helps?.[field] ?? help[field])}
            />
            {!isReadOnly && asks && (
              <SelectField
                id={fieldId(formId, choice)}
                label={`${labels?.[field] ?? timeLabels[field]}: that time happens twice (the clocks went back). Which one?`}
                options={occurredOnChoices}
                selectedKey={values[choice] ?? ''}
                onSelectionChange={(k) =>
                  setValue(choice, (k || undefined) as IncidentFormValues[typeof choice], { shouldDirty: true })
                }
                error={errors[choice]?.message}
              />
            )}
          </div>
        );
      })}
    </>
  );
}
