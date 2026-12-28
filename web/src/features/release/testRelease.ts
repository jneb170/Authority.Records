// Fixtures for the release screens' tests: a workbench read and a request as the API sends them (synthetic people).
import type {
  ReleaseCopy,
  ReleaseCopyElement,
  ReleaseFees,
  ReleaseFeeStatement,
  ReleaseLetter,
  ReleasePayment,
  ReleaseRequest,
  ReleaseRequestListItem,
} from './api';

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
    letters: [],
    letterKinds: [
      { kind: 'Clarification', label: 'Request for clarification', citation: "Gov't Code 552.222" },
      { kind: 'NoRecords', label: 'No responsive information', citation: "Gov't Code 552.221(f)" },
    ],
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
    lettersNotSent: 0,
    version: 'r1',
    ...over,
  };
}

/** A draft "more time" letter on the test request, still missing its hour (synthetic people). */
export function testLetter(over: Partial<ReleaseLetter> = {}): ReleaseLetter {
  return {
    id: '44444444-4444-4444-8444-444444444444',
    requestId: '22222222-2222-4222-8222-222222222222',
    requestNumber: 'R-2026-000003',
    requestClosed: false,
    sequence: 1,
    number: 'R-2026-000003-L1',
    kind: 'MoreTime',
    kindLabel: 'More time needed',
    citation: "Gov't Code 552.221(d)",
    status: 'Draft',
    recipientName: 'Avery Quill',
    address: 'newsdesk@example.com',
    about: null,
    body: null,
    availableOn: '2026-12-18',
    availableAt: null,
    unavailability: null,
    determination: null,
    enclosureConfirmed: false,
    signerUserId: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',
    signers: [{ userId: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', name: 'Dana Reyes' }],
    textFingerprint: 't1',
    preview: {
      agencyHeading: 'Demo Police Department',
      agencyAddressLine: '100 Main Street, Demo City, TX 75000',
      date: 'December 1, 2026',
      recipientName: 'Avery Quill',
      addressLines: ['newsdesk@example.com'],
      referenceLines: ['Request R-2026-000003, received November 24, 2026'],
      paragraphs: [
        { text: 'This letter concerns your request for information.', source: 'Opening' },
        {
          text: 'This office certifies that it cannot produce the requested information for inspection or duplication within 10 business days after the date the information was requested. The information will be available for inspection or duplication on December 18, 2026 at [hour].',
          source: 'Required',
        },
        { text: 'Please contact this office with any question.', source: 'Closing' },
      ],
      signerName: 'Dana Reyes',
      signerTitle: 'For the Officer for Public Information',
      enclosures: [],
      footer: 'Letter R-2026-000003-L1 (draft)',
    },
    missing: [
      {
        code: 'availableAt',
        message: 'Give the hour the information will be available: the law asks for a date and hour.',
      },
    ],
    nameWarnings: [],
    wordingReviewed: false,
    wordingReviewedBy: null,
    wordingReviewedAtUtc: null,
    delivery: null,
    promisePassed: false,
    cannotSend: null,
    outputNumber: null,
    sha256: null,
    finalAtUtc: null,
    finalByName: null,
    fileReady: false,
    unconfirmed: false,
    sentOn: null,
    sentMethod: null,
    certifiedMailNumber: null,
    sentByName: null,
    discardedAtUtc: null,
    discardReason: null,
    earliestSentOn: '2026-12-01',
    version: 'l1',
    ...over,
  };
}

/** The same letter made final and not yet marked sent. */
export function testFinalLetter(over: Partial<ReleaseLetter> = {}): ReleaseLetter {
  return testLetter({
    status: 'Final',
    availableAt: '14:30:00',
    missing: [],
    outputNumber: 'OUT-2026-000041',
    sha256: 'a'.repeat(64),
    finalAtUtc: '2026-12-01T16:00:00',
    finalByName: 'Dana Reyes',
    fileReady: true,
    version: 'l2',
    ...over,
  });
}

const noStep: ReleaseFeeStatement['allowed'] = {
  edit: false,
  tell: false,
  startLetter: false,
  answer: false,
  askDeposit: false,
  recordDeposit: false,
  waive: false,
  discard: false,
  logChangedRequest: false,
  depositRefused: null,
};

/** A draft estimate of 1,100 pages and an hour of labor: over $40, so it goes out as a letter. */
export function testStatement(
  over: Partial<Omit<ReleaseFeeStatement, 'allowed'>> & { allowed?: Partial<ReleaseFeeStatement['allowed']> } = {},
): ReleaseFeeStatement {
  const { allowed, ...rest } = over;
  return {
    id: '55555555-5555-4555-8555-555555555551',
    number: 'R-2026-000003-C1',
    kind: 'Estimate',
    status: 'Draft',
    totalCents: 128_00,
    dueCents: 128_00,
    separateBuildingsOrRemoteStorage: false,
    lessCostlyWay: null,
    combinedRequestIds: [],
    reason: null,
    replacesNumber: null,
    letterId: null,
    sentOn: null,
    sentMethod: null,
    itemized: false,
    needsLetter: true,
    answerDueOn: null,
    answer: null,
    answerLabel: null,
    answeredOn: null,
    produceByOn: null,
    unansweredSince: null,
    depositCents: null,
    depositAskedOn: null,
    depositDueBefore: null,
    depositReceivedOn: null,
    depositUnpaidSince: null,
    payByOn: null,
    waiverGround: null,
    waivedCents: 0,
    waiverReason: null,
    replaced: false,
    depositMostCents: null,
    createdAtUtc: '2026-12-03T15:00:00Z',
    createdByName: 'Dana Clerk',
    lines: [
      line('StandardPage', 'Standard paper copies', 1100, '1,100 pages', 10, '$0.10 a page', 110_00),
      {
        ...line('Labor', 'Labor: locating, compiling and copying', 4, '1 hour', 1500, '$15.00 an hour', 15_00),
        purpose: 'LocateAndCopy',
      },
      line('Overhead', 'Overhead', 0, '', 20, '20 percent', 3_00),
    ],
    version: 'version-1',
    ...rest,
    allowed: { ...noStep, ...(allowed ?? { edit: true, startLetter: true, discard: true }) },
  };
}

function line(
  kind: string,
  label: string,
  quantity: number,
  quantityText: string,
  rateCents: number,
  rateText: string,
  amountCents: number,
): ReleaseFeeStatement['lines'][number] {
  return {
    kind,
    label,
    purpose: null,
    quantity,
    quantityText,
    rateCents,
    rateText,
    amountCents,
    costCents: null,
    rule: null,
    note: null,
  };
}

export function testPayment(over: Partial<ReleasePayment> = {}): ReleasePayment {
  return {
    id: '66666666-6666-4666-8666-666666666661',
    sequence: 1,
    kind: 'Payment',
    statementId: null,
    amountCents: 60_00,
    paidOn: '2026-12-04',
    method: 'Check',
    methodLabel: 'Check',
    receiptNumber: '1187',
    payerName: null,
    note: null,
    createdAtUtc: '2026-12-04T15:00:00Z',
    byName: 'Dana Clerk',
    reversed: false,
    reversalReason: null,
    ...over,
  };
}

/** What a request costs at a Texas agency that confirmed the state's rates, with nothing charged yet. */
export function testFees(over: Partial<ReleaseFees> = {}): ReleaseFees {
  return {
    ratesConfirmed: true,
    rates: [],
    hasRules: true,
    statementOverCents: 40_00,
    statementCitation: "Gov't Code 552.2615(a)",
    pagesWithoutLabor: 50,
    largeStaff: true,
    depositOverCents: 100_00,
    finalChargeMaxCents: 40_00,
    finalChargeLimit:
      'No itemized statement was sent, so the charge may not exceed $40.00 (1 Tex. Admin. Code 70.7(a)).',
    statements: [],
    payments: [],
    chargedCents: 0,
    receivedCents: 0,
    receivedForEarlierCents: 0,
    balanceCents: 0,
    chargeTold: false,
    notices: [],
    combinable: [],
    reminders: ["A requester who asks gets a signed statement of the labor time, free (Gov't Code 552.261(b))."],
    ...over,
  };
}
