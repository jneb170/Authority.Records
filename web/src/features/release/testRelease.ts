// Fixtures for the release screens' tests: a workbench read and a request as the API sends them (synthetic people).
import type { ReleaseCopy, ReleaseCopyElement, ReleaseRequest, ReleaseRequestListItem } from './api';

export function element(
  over: Partial<ReleaseCopyElement> & Pick<ReleaseCopyElement, 'key' | 'label'>,
): ReleaseCopyElement {
  return {
    value: 'Value',
    isFreeText: false,
    isBasic: true,
    protection: 'None',
    protectionNote: null,
    confirmationKey: null,
    confirmed: false,
    decision: null,
    reasonCode: null,
    reasonLabel: null,
    note: null,
    reviewed: false,
    clerkSpans: [],
    mandatorySpans: [],
    changedSinceDecided: false,
    printedCitation: null,
    protectionPending: false,
    ...over,
  };
}

export const description = 'Teresa Sandoval reports a former partner followed her home. Call 972-555-0100.';

/** A basic information copy of a stalking report: a pseudonym victim, her name in the description, a location to confirm. */
export function testCopy(over: Partial<ReleaseCopy> = {}): ReleaseCopy {
  return {
    id: '11111111-1111-4111-8111-111111111111',
    requestId: '22222222-2222-4222-8222-222222222222',
    requestNumber: 'R-2026-000003',
    sequence: 1,
    kind: 'BasicInformation',
    status: 'Draft',
    incidentId: '33333333-3333-4333-8333-333333333333',
    recordNumber: 10014,
    incidentNumber: '26-004600',
    refusal: null,
    refusalText: null,
    withholdsUnseen: false,
    sections: [
      {
        title: 'Offense report',
        elements: [
          element({ key: 'incident.number', label: 'Incident number', value: '26-004600', decision: 'Included' }),
          element({
            key: 'incident.location',
            label: 'Location',
            value: '14th St & H Ave, Plano',
            protection: 'NeedsLocationConfirmation',
            protectionNote: 'Confirm the location is not a protected person’s residence or a shelter.',
            confirmationKey: 'incident.location',
          }),
          element({
            key: 'incident.description',
            label: 'Description',
            value: description,
            isFreeText: true,
            mandatorySpans: [
              {
                start: 0,
                length: 15,
                reasonCode: 'TX-PROTECTED',
                replacement: 'T.S.',
                printedCitation: "Gov't Code 552.101",
                reasonLabel: 'Protected person',
              },
              {
                start: 65,
                length: 12,
                reasonCode: 'TX-PROTECTED',
                replacement: null,
                printedCitation: "Gov't Code 552.101",
                reasonLabel: 'Protected person',
              },
            ],
          }),
        ],
      },
      {
        title: 'Persons',
        elements: [
          element({ key: 'person.aaaa.role', label: 'Person 1', value: 'Complainant (victim)', decision: 'Included' }),
          element({
            key: 'person.aaaa.name',
            label: 'Person 1, name',
            value: 'T.S.',
            protection: 'Pseudonym',
            protectionNote: 'A victim pseudonym is on file: the copy shows it in place of the name.',
          }),
          element({
            key: 'person.aaaa.details',
            label: 'Person 1, sex, race and age',
            value: null,
            protection: 'Withheld',
            protectionNote: 'A victim under a pseudonym.',
            decision: 'Withheld',
            reasonCode: 'TX-PROTECTED',
            reasonLabel: 'Protected person',
            printedCitation: "Gov't Code 552.101",
          }),
        ],
      },
    ],
    requiredConfirmations: [],
    reasons: [
      {
        code: 'TX-552.130',
        label: 'Driver license (552.130)',
        printedCitation: "Gov't Code 552.130",
        needsRuling: false,
        needsNote: false,
      },
      {
        code: 'TX-552.108(a)(1)',
        label: 'Interference (552.108(a)(1))',
        printedCitation: "Gov't Code 552.108(a)(1)",
        needsRuling: true,
        needsNote: false,
      },
      {
        code: 'Other',
        label: 'Other exception (name it in the note)',
        printedCitation: "Gov't Code ch. 552",
        needsRuling: true,
        needsNote: true,
      },
    ],
    undecided: 3,
    warnings: [],
    preparedBy: ['Jordan Pell'],
    createdAtUtc: '2026-12-01T15:00:00',
    issuedAtUtc: null,
    discardedAtUtc: null,
    version: 'v1',
    protectedReasonCode: 'TX-PROTECTED',
    protectedLine: "Information confidential by law was withheld (Gov't Code 552.101).",
    pseudonymBases: [{ code: 'StalkingRecordingIndecentAssault', label: 'Stalking victim (CCP ch. 58, subch. D)' }],
    hasRulingStep: true,
    ...over,
  };
}

export function testRequest(over: Partial<ReleaseRequest> = {}): ReleaseRequest {
  return {
    id: '22222222-2222-4222-8222-222222222222',
    number: 'R-2026-000003',
    requesterName: 'Avery Quill',
    requesterOrganization: 'Demo County Courier',
    requesterContact: 'newsdesk@example.com',
    requesterKind: 'Media',
    receivedAtUtc: '2026-11-24T15:30:00',
    receivedOn: '2026-11-24',
    receivedVia: 'Email',
    postmarkedOn: null,
    description: 'Basic information on report 26-004600.',
    status: 'Open',
    statusLabel: 'Open',
    disposition: null,
    closingSummary: null,
    closedAtUtc: null,
    assignedToUserId: null,
    assignedToName: null,
    dates: {
      dueOn: '2026-12-08',
      statutoryDueOn: '2026-12-08',
      statutoryCitation: "Gov't Code 552.301(b)",
      originalStatutoryDueOn: null,
      productionDueOn: '2026-12-08',
      productionCitation: "Gov't Code 552.221(d)",
      dueOnSetByHand: null,
      targetDueOn: '2026-12-08',
      rulingSubmissionDueOn: null,
      rulingSubmissionCitation: "Gov't Code 552.301(e)",
      productionPromisedOn: null,
      clarificationSentOn: null,
      clarificationMethod: null,
      clarificationWithdrawalOn: null,
      clockStartsOn: '2026-11-24',
      nextDate: '2026-12-08',
      nextDateKind: 'Due',
      businessDaysLeft: 2,
      flag: 'DueSoon',
    },
    entries: [],
    incidentIds: ['33333333-3333-4333-8333-333333333333'],
    incidents: [{ id: '33333333-3333-4333-8333-333333333333', recordNumber: 10014, incidentNumber: '26-004600' }],
    lawName: 'Texas Public Information Act',
    version: 'r1',
    copies: [],
    rulingNeeded: null,
    rulingRequestedLate: false,
    ...over,
  };
}

export function testListItem(over: Partial<ReleaseRequestListItem> = {}): ReleaseRequestListItem {
  return {
    id: '22222222-2222-4222-8222-222222222222',
    number: 'R-2026-000003',
    receivedOn: '2026-11-24',
    status: 'Open',
    statusLabel: 'Open',
    dueOn: '2026-12-08',
    nextDate: '2026-12-08',
    nextDateKind: 'Due',
    businessDaysLeft: 2,
    flag: 'DueSoon',
    assignedToUserId: null,
    assignedToName: null,
    version: 'r1',
    ...over,
  };
}
