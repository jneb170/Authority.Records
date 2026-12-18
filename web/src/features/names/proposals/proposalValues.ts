// A proposed update read two ways: the rows the screen compares (what the record holds now beside what was entered),
// and the form values "Copy into the record" puts over the name's form, as the Blazor name page's ProposalRows and
// CopyProposalIntoFormAsync did (NameDetails.razor, removed in classic retirement B8d). Only the details the proposal holds;
// every other field is left as it is.
import type { Name } from '../api';
import { NamePicklists } from '../api';
import { calendarDate, formatDate, formatHeight } from '../nameDisplay';
import { phone } from '../nameCards';
import type { NameFormValues } from '../nameForm';
import type { NameProposedUpdate, NameProposedValues } from './proposalsApi';

/** One compared detail: its label, what the record holds now (undefined: nothing) and what was entered. */
export interface ProposalRow {
  label: string;
  current: string | undefined;
  proposed: string;
}

type Label = (type: string, id: string | null | undefined) => string | undefined;

const has = <T>(v: T | null | undefined): v is T => v !== null && v !== undefined;
const text = (v: string | null | undefined) => (v && v.trim() !== '' ? v : undefined);
const date = (v: string | null | undefined) => formatDate(calendarDate(v));
const yesNo = (v: boolean) => (v ? 'Yes' : 'No');
const weight = (v: number | null | undefined) => (has(v) ? `${v} lb` : undefined);

/** The picklist values a proposal names, with their types, so their labels can be read with the record's own. */
export function proposalPicklistIds(v: NameProposedValues): { type: string; id: string | null | undefined }[] {
  return [
    { type: NamePicklists.suffix, id: v.suffixId },
    { type: NamePicklists.sex, id: v.sexId },
    { type: NamePicklists.race, id: v.raceId },
    { type: NamePicklists.ethnicity, id: v.ethnicityId },
    { type: NamePicklists.hairColor, id: v.hairColorId },
    { type: NamePicklists.eyeColor, id: v.eyeColorId },
    { type: NamePicklists.skinTone, id: v.skinToneId },
    { type: NamePicklists.state, id: v.driversLicenseStateId },
  ];
}

/**
 * The rows of a proposal, in the order of the Blazor page's table. The SSN is shown only as the API answers it: the
 * record's and the proposal's both masked.
 */
export function proposalRows(v: NameProposedValues, name: Name, label: Label): ProposalRow[] {
  const rows: ProposalRow[] = [];
  const add = (show: boolean, row: () => ProposalRow) => {
    if (show) rows.push(row());
  };
  const pick = (title: string, type: string, current: string | null | undefined, proposed: string | null | undefined) =>
    add(has(proposed), () => ({ label: title, current: label(type, current), proposed: label(type, proposed) ?? '' }));
  add(has(v.firstName), () => ({ label: 'First name', current: text(name.firstName), proposed: v.firstName ?? '' }));
  add(has(v.middleName), () => ({
    label: 'Middle name',
    current: text(name.middleName),
    proposed: v.middleName ?? '',
  }));
  pick('Suffix', NamePicklists.suffix, name.suffixId, v.suffixId);
  pick('Sex', NamePicklists.sex, name.sexId, v.sexId);
  pick('Race', NamePicklists.race, name.raceId, v.raceId);
  pick('Ethnicity', NamePicklists.ethnicity, name.ethnicityId, v.ethnicityId);
  add(has(v.dateOfBirth), () => ({
    label: 'Date of birth',
    current: date(name.dateOfBirth),
    proposed: date(v.dateOfBirth) ?? '',
  }));
  add(has(v.placeOfBirth), () => ({
    label: 'Place of birth',
    current: text(name.placeOfBirth),
    proposed: v.placeOfBirth ?? '',
  }));
  add(has(v.heightInches), () => ({
    label: 'Height',
    current: formatHeight(name.heightInches),
    proposed: formatHeight(v.heightInches) ?? '',
  }));
  add(has(v.weightLbs), () => ({
    label: 'Weight',
    current: weight(name.weightLbs),
    proposed: weight(v.weightLbs) ?? '',
  }));
  pick('Hair', NamePicklists.hairColor, name.hairColorId, v.hairColorId);
  pick('Eyes', NamePicklists.eyeColor, name.eyeColorId, v.eyeColorId);
  pick('Skin tone', NamePicklists.skinTone, name.skinToneId, v.skinToneId);
  add(has(v.driversLicenseNumber), () => ({
    label: 'Driver’s license number',
    current: text(name.driversLicenseNumber),
    proposed: v.driversLicenseNumber ?? '',
  }));
  pick('License state', NamePicklists.state, name.driversLicenseStateId, v.driversLicenseStateId);
  add(has(v.socialSecurityNumber), () => ({
    label: 'SSN',
    current: text(name.socialSecurityNumber),
    proposed: v.socialSecurityNumber ?? '',
  }));
  add(has(v.localNumber), () => ({
    label: 'Local number',
    current: text(name.localNumber),
    proposed: v.localNumber ?? '',
  }));
  for (const [title, number, extension, currentNumber, currentExtension] of [
    ['Primary phone', v.primaryPhone, v.primaryPhoneExtension, name.primaryPhone, name.primaryPhoneExtension],
    ['Work phone', v.workPhone, v.workPhoneExtension, name.workPhone, name.workPhoneExtension],
    ['Other phone', v.otherPhone, v.otherPhoneExtension, name.otherPhone, name.otherPhoneExtension],
  ] as const)
    add(has(number) || has(extension), () => ({
      label: title,
      current: phone(currentNumber, currentExtension),
      // An extension alone (the server proposes the pair when either differs) still shows.
      proposed: phone(number, extension) ?? (extension ? `ext. ${extension}` : ''),
    }));
  add(has(v.deceasedDate), () => ({
    label: 'Date of death',
    current: date(name.deceasedDate),
    proposed: date(v.deceasedDate) ?? '',
  }));
  add(has(v.isCitizen), () => ({
    label: 'US citizen',
    current: yesNo(name.isCitizen),
    proposed: yesNo(Boolean(v.isCitizen)),
  }));
  add(has(v.fingerprintClassification), () => ({
    label: 'Fingerprint class',
    current: text(name.fingerprintClassification),
    proposed: v.fingerprintClassification ?? '',
  }));
  add(has(v.modusOperandi), () => ({
    label: 'Modus operandi',
    current: text(name.modusOperandi),
    proposed: v.modusOperandi ?? '',
  }));
  return rows;
}

/**
 * The form values "Copy into the record" sets: only the details the proposal holds, over what the form has. A phone
 * is a number and its extension together, as the Blazor page copies them. A proposed SSN goes in as its masked value
 * with the proposal's id (the save sends both and the server takes the number); never as typed digits.
 */
export function proposalFormValues(proposal: NameProposedUpdate): Partial<NameFormValues> {
  const v = proposal.values;
  const out: Partial<NameFormValues> = {};
  const str = (s: string | null | undefined) => s ?? '';
  if (has(v.firstName)) out.firstName = v.firstName;
  if (has(v.middleName)) out.middleName = v.middleName;
  if (has(v.suffixId)) out.suffixId = v.suffixId;
  if (has(v.sexId)) out.sexId = v.sexId;
  if (has(v.raceId)) out.raceId = v.raceId;
  if (has(v.ethnicityId)) out.ethnicityId = v.ethnicityId;
  if (has(v.dateOfBirth)) out.dateOfBirth = calendarDate(v.dateOfBirth) ?? '';
  if (has(v.placeOfBirth)) out.placeOfBirth = v.placeOfBirth;
  if (has(v.heightInches)) {
    out.heightFeet = String(Math.floor(v.heightInches / 12));
    out.heightInches = String(v.heightInches % 12);
  }
  if (has(v.weightLbs)) out.weightLbs = String(v.weightLbs);
  if (has(v.hairColorId)) out.hairColorId = v.hairColorId;
  if (has(v.eyeColorId)) out.eyeColorId = v.eyeColorId;
  if (has(v.skinToneId)) out.skinToneId = v.skinToneId;
  if (has(v.driversLicenseNumber)) out.driversLicenseNumber = v.driversLicenseNumber;
  if (has(v.driversLicenseStateId)) out.driversLicenseStateId = v.driversLicenseStateId;
  if (has(v.socialSecurityNumber) && v.socialSecurityNumber !== '') {
    out.ssnProposalId = proposal.id;
    out.ssnProposalMasked = v.socialSecurityNumber;
    out.ssnReplace = true;
    out.ssn = '';
  }
  if (has(v.localNumber)) out.localNumber = v.localNumber;
  if (has(v.primaryPhone) || has(v.primaryPhoneExtension)) {
    out.primaryPhone = str(v.primaryPhone);
    out.primaryPhoneExtension = str(v.primaryPhoneExtension);
  }
  if (has(v.workPhone) || has(v.workPhoneExtension)) {
    out.workPhone = str(v.workPhone);
    out.workPhoneExtension = str(v.workPhoneExtension);
  }
  if (has(v.otherPhone) || has(v.otherPhoneExtension)) {
    out.otherPhone = str(v.otherPhone);
    out.otherPhoneExtension = str(v.otherPhoneExtension);
  }
  if (has(v.deceasedDate)) out.deceasedDate = calendarDate(v.deceasedDate) ?? '';
  if (has(v.isCitizen)) out.isCitizen = v.isCitizen;
  if (has(v.fingerprintClassification)) out.fingerprintClassification = v.fingerprintClassification;
  if (has(v.modusOperandi)) out.modusOperandi = v.modusOperandi;
  return out;
}
