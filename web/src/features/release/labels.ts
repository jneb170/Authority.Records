// The words for the release area's codes (Modules.Records.Domain/Common/ReleaseRequests.cs, ReleaseCopies.cs and
// VictimPseudonyms.cs). The server sends codes; where it also sends a label (a status, an entry, a basis) the screens
// show the server's. These are for the codes it sends bare: choices in a form, a filter, a list's next date.

export interface Choice<T extends string = string> {
  id: T;
  label: string;
}

/** ReleaseRequests.Statuses. The server's StatusLabel words "Ruling requested" for the agency's state. */
export const requestStatuses = ['Open', 'AwaitingClarification', 'RulingRequested', 'Closed'] as const;
export type RequestStatus = (typeof requestStatuses)[number];

export const statusChoices: Choice<RequestStatus>[] = [
  { id: 'Open', label: 'Open' },
  { id: 'AwaitingClarification', label: 'Awaiting clarification' },
  { id: 'RulingRequested', label: 'Ruling requested' },
  { id: 'Closed', label: 'Closed' },
];

/** ReleaseDueWindows: the queue's due filter (D9). */
export const dueWindows = ['All', 'Attention', 'Overdue', 'DueSoon'] as const;
export type DueWindow = (typeof dueWindows)[number];

export const dueChoices: Choice<DueWindow>[] = [
  { id: 'All', label: 'Any date' },
  { id: 'Attention', label: 'Overdue or due soon' },
  { id: 'Overdue', label: 'Overdue' },
  { id: 'DueSoon', label: 'Due soon' },
];

/** ReleaseRequestListItemDto.NextDateKind (ReleaseRequestClock): what the next date is, each until the step that meets it. */
export function nextDateLabel(kind: string | null | undefined): string {
  switch (kind) {
    case 'Due':
      return 'Response due';
    case 'Decision':
      return 'Last day to ask for a ruling';
    case 'RequesterNotice':
      return 'Tell the requester of the ruling request';
    case 'RulingSubmission':
      return 'Send the information for the ruling';
    case 'ProductionPromised':
      return 'Promised production date';
    case 'ClarificationWithdrawal':
      return 'Withdrawn if no answer by';
    default:
      return kind ?? '';
  }
}

/** The queue's flag, as text: colour only repeats it. */
export function flagLabel(flag: string | null | undefined): string | undefined {
  return flag === 'Overdue' ? 'Overdue' : flag === 'DueSoon' ? 'Due soon' : undefined;
}

/** ReleaseRequests.RequesterKinds (D3): for the agency's own reporting; it changes nothing about what is released. */
export const requesterKinds: Choice[] = [
  { id: 'Public', label: 'Member of the public' },
  { id: 'Media', label: 'News media' },
  { id: 'Attorney', label: 'Attorney' },
  { id: 'Insurer', label: 'Insurer' },
  { id: 'PartyToRecord', label: 'Party to the record' },
  { id: 'OtherAgency', label: 'Another agency' },
  { id: 'Other', label: 'Other' },
];

/** ReleaseRequests.ReceivedVia. */
export const receivedVia: Choice[] = [
  { id: 'Email', label: 'E-mail' },
  { id: 'Mail', label: 'Mail' },
  { id: 'InPerson', label: 'In person' },
  { id: 'Fax', label: 'Fax' },
  { id: 'Portal', label: 'Online portal' },
  { id: 'Other', label: 'Other' },
];

/** ReleaseRequests.Dispositions, on closing (D7). */
export const dispositions: Choice[] = [
  { id: 'ReleasedInFull', label: 'Released in full' },
  { id: 'ReleasedInPart', label: 'Released in part' },
  { id: 'Withheld', label: 'Withheld' },
  { id: 'NoResponsiveRecords', label: 'No responsive records' },
  { id: 'Withdrawn', label: 'Withdrawn' },
  { id: 'Other', label: 'Other' },
];

/** ReleaseRequests.ClarificationMethods (D6): only certified mail, or e-mail for an e-mailed request, lets it lapse. */
export const clarificationMethods: Choice[] = [
  { id: 'CertifiedMail', label: "Certified mail to the requester's address" },
  { id: 'Email', label: "E-mail to the requester's address" },
  { id: 'Other', label: 'Another way' },
];

export const labelOf = (choices: Choice[], id: string | null | undefined) =>
  choices.find((c) => c.id === id)?.label ?? id ?? '';

/**
 * The steps a clerk records on a request (RecordReleaseRequestStepCommand): the clarification and ruling steps, and
 * ReleaseRequests.ClerkEntryKinds. A copy issued, a closing and a reopening are written by their own commands.
 */
export const stepKinds = [
  'ClarificationSent',
  'ClarificationAnswered',
  'RulingRequested',
  'RequesterNotified',
  'RulingSubmitted',
  'ProductionDateCertified',
  'NoRecordsNotice',
  'PreviousDetermination',
  'Note',
] as const;
export type StepKind = (typeof stepKinds)[number];

/**
 * A step's words, plain for every state: the entry the server writes carries the state's citation where its law has
 * one (ReleaseRequests.EntryLabel).
 */
export function stepLabel(kind: StepKind): string {
  switch (kind) {
    case 'ClarificationSent':
      return 'Clarification requested from the requester';
    case 'ClarificationAnswered':
      return "Requester's clarification received";
    case 'RulingRequested':
      return 'Ruling requested';
    case 'RequesterNotified':
      return 'Requester notified of the ruling request';
    case 'RulingSubmitted':
      return 'Comments and information sent for the ruling';
    case 'ProductionDateCertified':
      return 'Production date certified to the requester';
    case 'NoRecordsNotice':
      return 'No responsive information notice sent';
    case 'PreviousDetermination':
      return 'Withheld under a previous determination';
    case 'Note':
      return 'Note';
  }
}

/** What each step's form asks for beyond its date. */
export function stepNeeds(kind: StepKind) {
  return {
    method: kind === 'ClarificationSent',
    restart: kind === 'ClarificationAnswered',
    /** The note names the determination, or is the note itself. */
    noteRequired: kind === 'PreviousDetermination' || kind === 'Note',
    noteLabel:
      kind === 'PreviousDetermination'
        ? 'The previous determination relied on'
        : kind === 'Note'
          ? 'Note'
          : kind === 'ClarificationAnswered'
            ? 'Note (why the clock restarts, if it does)'
            : 'Note (optional)',
    dateLabel: kind === 'ProductionDateCertified' ? 'Date the information will be available' : 'Date of the step',
  };
}

/** ReleaseCopies.Kinds (D11). */
export function copyKindLabel(kind: string): string {
  return kind === 'BasicInformation' ? 'Basic information' : kind === 'Report' ? 'Release copy of the report' : kind;
}

/** ReleaseCopies.Statuses. */
export function copyStatusLabel(status: string): string {
  return status === 'Draft'
    ? 'Being prepared'
    : status === 'Issued'
      ? 'Issued'
      : status === 'Discarded'
        ? 'Discarded'
        : status;
}

/** VictimPseudonyms.Duties, as VictimPseudonyms.DutyLabel words them. */
export function dutyLabel(duty: string): string {
  switch (duty) {
    case 'ProsecutorNotified':
      return 'Prosecutor notified of the pseudonym';
    case 'FormCopySent':
      return 'Copy of the form sent to each other agency or office investigating or prosecuting';
    case 'VictimGivenCopy':
      return 'Victim given a copy of the completed form';
    default:
      return duty;
  }
}

/**
 * The protections an element can carry (ReleaseProtection), as the workbench names them. Text first: the colour of
 * the badge only repeats it.
 */
export function protectionLabel(protection: string): string | undefined {
  switch (protection) {
    case 'Withheld':
      return 'Withheld by law';
    case 'Pseudonym':
      return 'Pseudonym on file';
    case 'NeedsAgeConfirmation':
      return 'Age to confirm';
    case 'NeedsLocationConfirmation':
      return 'Location to confirm';
    case 'Unreadable':
      return 'You cannot read this';
    default:
      return undefined;
  }
}

// ----- Letters to the requester (Modules.Records.Domain/Common/ReleaseLetters.cs) ----------------------------------

/** ReleaseLetters.Statuses. A final letter is "not sent" until somebody records that it went out. */
export function letterStatusLabel(status: string): string {
  return status === 'Draft'
    ? 'Draft'
    : status === 'Final'
      ? 'Final, not sent'
      : status === 'Sent'
        ? 'Sent'
        : status === 'Discarded'
          ? 'Thrown away'
          : status;
}

/** ReleaseLetters.SentMethods, as ReleaseLetters.SentMethodLabel words them. */
export const sentMethods: Choice[] = [
  { id: 'FirstClassMail', label: 'First-class mail' },
  { id: 'CertifiedMail', label: 'Certified mail' },
  { id: 'Email', label: 'E-mail' },
  { id: 'InPerson', label: 'In person' },
  { id: 'Fax', label: 'Fax' },
];

/** ReleaseLetters.Unavailabilities. */
export const unavailabilities: Choice[] = [
  { id: 'InActiveUse', label: 'In active use' },
  { id: 'InStorage', label: 'In storage' },
];

// ----- What a request costs (Modules.Records.Domain/Common/ReleaseFees.cs and Entities/ReleaseFeeStatement.cs) ------

/** ReleaseFeeStatements.Kinds. An estimate over the law's amount goes out as a letter; the letter calls it a statement. */
export function feeStatementLabel(kind: string): string {
  return kind === 'Estimate'
    ? 'Estimate'
    : kind === 'FinalCharge'
      ? 'Final charge'
      : kind === 'EarlierUnpaid'
        ? 'Deposit for earlier unpaid amounts'
        : kind;
}

/** ReleaseFeeStatements.Statuses. */
export function feeStatusLabel(status: string): string {
  return status === 'Draft' ? 'Draft' : status === 'Sent' ? 'Told the requester' : status;
}

/** How a line's quantity is typed (ReleaseFeeLineInput): counted, in hours, in minutes, or what the thing cost. */
export type FeeUnit = 'count' | 'hours' | 'minutes' | 'cost';

/** ReleaseFees.LineKinds, in the order they print, as ReleaseFees.LineLabel words them. */
export const feeLineKinds: (Choice & { unit: FeeUnit; amount: string })[] = [
  { id: 'StandardPage', label: 'Standard paper copies', unit: 'count', amount: 'Pages' },
  { id: 'OversizePage', label: 'Oversize paper copies', unit: 'count', amount: 'Pages' },
  { id: 'Disc', label: 'CD or diskette', unit: 'count', amount: 'How many' },
  { id: 'Dvd', label: 'DVD', unit: 'count', amount: 'How many' },
  { id: 'VhsTape', label: 'VHS video cassette', unit: 'count', amount: 'How many' },
  { id: 'AudioCassette', label: 'Audio cassette', unit: 'count', amount: 'How many' },
  { id: 'OtherMedia', label: 'Other media or specialty paper', unit: 'cost', amount: 'Cost ($)' },
  { id: 'Labor', label: 'Labor', unit: 'hours', amount: 'Hours' },
  { id: 'Programming', label: 'Programming', unit: 'hours', amount: 'Hours' },
  { id: 'Mainframe', label: 'Mainframe computer time', unit: 'minutes', amount: 'Minutes' },
  { id: 'Midsize', label: 'Midsize computer time', unit: 'minutes', amount: 'Minutes' },
  { id: 'ClientServer', label: 'Client/server computer time', unit: 'minutes', amount: 'Minutes' },
  { id: 'Pc', label: 'PC or LAN computer time', unit: 'minutes', amount: 'Minutes' },
  { id: 'Retrieval', label: 'Retrieval from remote storage', unit: 'cost', amount: 'Cost ($)' },
  { id: 'Supplies', label: 'Supplies', unit: 'cost', amount: 'Cost ($)' },
  { id: 'Postage', label: 'Postage and shipping', unit: 'cost', amount: 'Cost ($)' },
  { id: 'CardFee', label: "Card company's transaction fee", unit: 'cost', amount: 'Cost ($)' },
  { id: 'OtherLaw', label: 'Charge set by another law', unit: 'cost', amount: 'Amount ($)' },
];

/** ReleaseFees.LaborPurposes. */
export const laborPurposes: Choice[] = [
  { id: 'LocateAndCopy', label: 'Locating, compiling and copying' },
  { id: 'RedactMandatory', label: 'Blacking out what a mandatory exception makes confidential' },
  { id: 'DecideOrRuling', label: 'Deciding what to withhold, or asking for a ruling' },
  { id: 'RedactChosen', label: 'Blacking out what the agency chooses to withhold' },
];

/** ReleaseFeeStatements.Answers (Texas: 552.2615(b)(1) to (3)). */
export const feeAnswers: Choice[] = [
  { id: 'Accepted', label: 'Accepted the estimated charges' },
  { id: 'Modified', label: 'Changed the request' },
  { id: 'Complained', label: 'Sent a complaint of overcharging to the Attorney General' },
];

/** ReleaseFeeStatements.WaiverGrounds. */
export const waiverGrounds: Choice[] = [
  { id: 'PublicInterest', label: 'In the public interest: the copy primarily benefits the general public' },
  { id: 'CollectionCostsMore', label: 'Collecting the charge would cost more than the charge' },
];

/** ReleasePayments.Methods. */
export const paymentMethods: Choice[] = [
  { id: 'Cash', label: 'Cash' },
  { id: 'Check', label: 'Check' },
  { id: 'MoneyOrder', label: 'Money order' },
  { id: 'CardAtCounter', label: 'Card at the counter' },
];
