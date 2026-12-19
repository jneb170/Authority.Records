// An unidentified person put on the report from Add a person (backlog-react-usability item 5): "unknown suspect, male,
// 20 to 30, red hoodie". As the master-indices plan has it, an unknown person is a name marked unidentified, so the
// report's copy, the badge and NIBRS read them as any other person, with the estimated age and the description on the
// report. The form creates that name (POST /names, isUnidentified), puts it on the report in the role (POST
// /incidents/{id}/persons) and, when an age or a description was given, saves the row (PUT .../persons/{involvementId}):
// the same three requests a writer could send one at a time, so every permission, validation and audit rule applies as
// it does to them. Nothing here decides what the server allows.
import type { CreateNameRequest } from '../../api/names';
import { heightError, heightInches } from '../../components/typedHeight';
import { personRowIssues, toUpdateRequest, type UpdateReportPersonRequest } from './people';

/**
 * The last name an unidentified person's record is given (the server requires one). Matching never reads it: a name
 * marked unidentified is matched on nothing (the master-indices plan) and found by its record number only.
 */
export const unidentifiedLastName = 'Unknown';

/** What the form takes for someone not identified: how they looked (the name record), their age and description (the report). */
export interface UnidentifiedValues {
  sexId: string;
  raceId: string;
  ethnicityId: string;
  /** As typed (510, 5-10, 5'10" or 70): components/typedHeight.ts. */
  height: string;
  weightLbs: string;
  hairColorId: string;
  eyeColorId: string;
  ageLow: string;
  ageHigh: string;
  description: string;
}

export type UnidentifiedField = keyof UnidentifiedValues;

export const emptyUnidentified: UnidentifiedValues = {
  sexId: '',
  raceId: '',
  ethnicityId: '',
  height: '',
  weightLbs: '',
  hairColorId: '',
  eyeColorId: '',
  ageLow: '',
  ageHigh: '',
  description: '',
};

/** The fields that describe the person on their name record: fixed once that record is created. */
export const nameRecordFields: readonly UnidentifiedField[] = [
  'sexId',
  'raceId',
  'ethnicityId',
  'height',
  'weightLbs',
  'hairColorId',
  'eyeColorId',
];

/** The weight rule of the name validators (1 to 1000 lb), in their words. */
const weightMessage = 'Weight must be between 1 and 1000 lbs.';

/**
 * The form's problems before anything is sent, in the words the server's validators use (the name's height and weight,
 * the report row's estimated age and description), so a user fixing one sees what the server would answer.
 */
export function unidentifiedIssues(v: UnidentifiedValues): Partial<Record<UnidentifiedField, string>> {
  const issues: Partial<Record<UnidentifiedField, string>> = {};
  const height = heightError(v.height);
  if (height) issues.height = height;
  const weight = v.weightLbs.trim();
  if (weight && !(/^\d+$/.test(weight) && Number(weight) >= 1 && Number(weight) <= 1000))
    issues.weightLbs = weightMessage;
  // The row's own checks; its role is the Add form's, checked there.
  const row = personRowIssues(
    { roleId: '-', statement: '', ageLow: v.ageLow, ageHigh: v.ageHigh, description: v.description },
    true,
  );
  if (row.ageLow) issues.ageLow = row.ageLow;
  if (row.ageHigh) issues.ageHigh = row.ageHigh;
  if (row.description) issues.description = row.description;
  return issues;
}

/** The name record for someone not identified: a person marked unidentified, with how they looked. */
export function unidentifiedNameRequest(v: UnidentifiedValues): CreateNameRequest {
  const orNull = (s: string) => s.trim() || null;
  return {
    nameType: 'Person',
    isUnidentified: true,
    lastOrBusinessName: unidentifiedLastName,
    sexId: orNull(v.sexId),
    raceId: orNull(v.raceId),
    ethnicityId: orNull(v.ethnicityId),
    heightInches: heightInches(v.height),
    weightLbs: v.weightLbs.trim() ? Number(v.weightLbs.trim()) : null,
    hairColorId: orNull(v.hairColorId),
    eyeColorId: orNull(v.eyeColorId),
    isCitizen: false,
    // Nothing was searched: an unidentified name matches no other (the master-indices plan).
    reviewedMatchNameIds: [],
    notDuplicateReason: null,
  };
}

/**
 * The report row's save that carries the estimated age and description, in the role the person was added in; undefined
 * when neither was given, so nothing more is sent. No statement is recorded: it is given on the row.
 */
export function unidentifiedRowRequest(v: UnidentifiedValues, roleId: string): UpdateReportPersonRequest | undefined {
  const request = toUpdateRequest(
    { roleId, statement: '', ageLow: v.ageLow, ageHigh: v.ageHigh, description: v.description },
    true,
  );
  return request.estimatedAgeLow == null && request.estimatedAgeHigh == null && !request.descriptionAtTime
    ? undefined
    : request;
}

/**
 * What the row's save was to keep, for the user to give again when it was refused after the person was added: "about 20
 * to 30; “Red hoodie”".
 */
export function rowDetailsText(v: UnidentifiedValues): string {
  const low = v.ageLow.trim();
  const high = v.ageHigh.trim();
  const parts: string[] = [];
  if (low || high) parts.push(low && high && low !== high ? `about ${low} to ${high}` : `about ${low || high}`);
  const description = v.description.trim();
  if (description) parts.push(`“${description}”`);
  return parts.join('; ');
}

/** The form's field a validation error from the name's create names, if any. */
export function unidentifiedFieldFor(serverName: string): UnidentifiedField | undefined {
  const key = (serverName.split('.').pop() ?? serverName).toLowerCase();
  switch (key) {
    case 'sexid':
      return 'sexId';
    case 'raceid':
      return 'raceId';
    case 'ethnicityid':
      return 'ethnicityId';
    case 'heightinches':
      return 'height';
    case 'weightlbs':
      return 'weightLbs';
    case 'haircolorid':
      return 'hairColorId';
    case 'eyecolorid':
      return 'eyeColorId';
    default:
      return undefined;
  }
}
