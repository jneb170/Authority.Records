// What a scanned licence fills in on the new-name form (the classic page's ApplyScan, NameCreate.razor): a field the
// card left empty keeps what the user typed. The server returns names in ordinary case and codes as the agency's
// picklist ids, so nothing is converted here.
import { calendarDate } from './nameDisplay';
import type { LicenceScan } from './api';
import type { NameFormValues } from './nameForm';

/** The values to set on the form: only the fields the scan could read. */
export function scanToValues(scan: LicenceScan): Partial<NameFormValues> {
  const out: Partial<NameFormValues> = { nameType: 'Person' };
  const set = <K extends keyof NameFormValues>(key: K, value: NameFormValues[K] | null | undefined) => {
    if (value !== null && value !== undefined) out[key] = value;
  };
  set('lastOrBusinessName', scan.lastName);
  set('firstName', scan.firstName);
  set('middleName', scan.middleName);
  set('suffixId', scan.suffixId);
  set('dateOfBirth', calendarDate(scan.dateOfBirth));
  set('sexId', scan.sexId);
  set('raceId', scan.raceId);
  set('ethnicityId', scan.ethnicityId);
  if (scan.heightInches !== null && scan.heightInches !== undefined) {
    out.heightFeet = String(Math.floor(scan.heightInches / 12));
    out.heightInches = String(scan.heightInches % 12);
  }
  set('weightLbs', scan.weightLbs === null || scan.weightLbs === undefined ? undefined : String(scan.weightLbs));
  set('eyeColorId', scan.eyeColorId);
  set('hairColorId', scan.hairColorId);
  set('driversLicenseNumber', scan.driversLicenseNumber);
  set('driversLicenseStateId', scan.driversLicenseStateId);
  return out;
}
