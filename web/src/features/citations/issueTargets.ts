// Where each item of the issue checklist (GET /citations/{id}/issue-check, roadmap 2.6) is supplied: the codes are the
// server's (CitationIssueRequirements), the ids are this screen's fields. The first that exists on the page wins, so an
// item links to its field while the citation is edited and to its card's heading otherwise. A code not listed here (a
// new one the server adds) links nowhere: its message is still shown.
import { fieldId } from '../../components/form';
import { citationFormId } from './CitationEditing';

const field = (name: string) => fieldId(citationFormId, name);

const targets: Record<string, string[]> = {
  DefendantName: [field('sLastOrBusinessName'), 'citation-defendant-title'],
  DefendantAddress: [field('sPrimaryAddress'), 'citation-defendant-title'],
  DefendantDateOfBirth: [field('sDateOfBirth'), 'citation-defendant-title'],
  DefendantRaceOrEthnicity: [field('sRaceId'), field('sEthnicityId'), 'citation-defendant-title'],
  DriversLicense: [field('sDriversLicenseNumber'), 'citation-defendant-title'],
  Offense: [field('fPrimary'), field('violationFlags'), field('description'), 'citation-violation-title'],
  // Met only by the source and the section together: the source comes first.
  ViolationStatute: [field('fSourceTypeId'), field('fSection'), 'citation-violation-title'],
  // The offense's date and time is the citation's issue date.
  OffenseDateTime: [field('issueDate'), 'citation-details-title'],
  OffenseLocation: [field('locationId'), field('fOccurredAt'), 'citation-place-title', 'citation-details-title'],
  Officer: [field('oName'), 'citation-officer-title'],
  OfficerIdentifier: [field('oBadge'), 'citation-officer-title'],
  OfficerUnit: [field('oUnit'), 'citation-officer-title'],
  Court: [field('courtId'), 'citation-details-title'],
  CourtAddress: [field('fAppearanceLocationId'), 'citation-court-title'],
  AppearanceDateTime: [field('fAppearance'), 'citation-court-title'],
  AppearanceTooSoon: [field('fAppearance'), 'citation-court-title'],
  AppearanceUnderStateFloor: [field('fAppearance'), 'citation-court-title'],
  VehiclePlate: [field('vPlateNumber'), 'citation-vehicle-title'],
  // The answer to "From a motor vehicle stop?", or the stop itself, recorded in its own section.
  StopData: [field('fromMotorVehicleStop'), 'citation-stop-title'],
  DefendantSignature: [field('fDefendantSig'), 'citation-acknowledgement-title'],
};

/** The element ids that supply a checklist item, in order of preference; empty for a code this screen does not know. */
export const issueTargets = (code: string): string[] => targets[code] ?? [];
