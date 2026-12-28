// What a request asks for, by its kind (roadmap 1.11, D14, D17 and D18): which fields each kind takes, the checks a user need not be
// refused for, and the body sent. It mirrors EvidenceDispositionTerms.ProblemFor and EvidenceStateTerms, so that no field is sent with a
// kind that does not take it (a 400); which item needs which of the law's fields is the server's to say.
import type { DispositionTerms, StateTerms, TermsRequest } from './dispositionApi';
import { takesAnOrder } from './dispositionApi';
import type { Errors } from './formErrors';
import type { DispositionKind, OwnerNotice, ReleaseGround } from './labels';

export const termsLabels: Record<string, string> = {
  kind: 'What should become of it',
  tags: 'Tags',
  reason: 'Reason',
  party: 'Outside party',
  partyReference: 'Their reference',
  method: 'How it is destroyed',
  reviewOn: 'Look at it again on',
  recipient: 'Who it goes back to',
  order: 'Order of the register',
  directs: 'Does the order itself direct this?',
  orderCourt: 'Court',
  orderNumber: 'Order number',
  condition: 'The order’s condition',
  ground: 'Ground on which it may go',
  defendantOn: 'Proof of the defendant’s notice',
  attorneyOn: 'Notice mailed to their last attorney',
  courtOn: 'Notice mailed to the convicting court',
  retentionOn: 'Notice of how long it is kept',
  ownerNotice: 'How the owner was told',
  ownerNoticeOn: 'Day the owner was told',
  value: 'Fair market value',
  saleOn: 'Notice of the sale published',
  returnNoticeOn: 'Notice of how the firearm is returned',
  contested: 'Does anyone contest whose it is?',
  requestedOn: 'Owner’s written request',
};

/** The server's names of the fields (their last part, lower-cased) and the form's. */
const serverFields: Record<string, string> = {
  kind: 'kind',
  tags: 'tags',
  addtags: 'tags',
  itemids: 'tags',
  reason: 'reason',
  partycode: 'party',
  partyreference: 'partyReference',
  destructionmethodcode: 'method',
  reviewon: 'reviewOn',
  recipientnameid: 'recipient',
  courtorderid: 'order',
  orderdirectsdisposition: 'directs',
  ordercourt: 'orderCourt',
  ordernumber: 'orderNumber',
  ordercondition: 'condition',
  ground: 'ground',
  defendantnoticeprovedon: 'defendantOn',
  attorneynoticemailedon: 'attorneyOn',
  courtnoticemailedon: 'courtOn',
  retentionnoticeon: 'retentionOn',
  ownernotice: 'ownerNotice',
  ownernoticeon: 'ownerNoticeOn',
  fairmarketvalue: 'value',
  salenoticeon: 'saleOn',
  returnnoticeon: 'returnNoticeOn',
  ownershipcontested: 'contested',
  returnrequestedon: 'requestedOn',
};

export const termsFieldFor = (key: string) => serverFields[key];

export const termsCodeFields: Record<string, string> = {
  'evidence.party': 'party',
  'evidence.disposition.method': 'method',
  'evidence.disposition.order': 'order',
  'evidence.disposition.recipient': 'recipient',
};

export const goesToAParty = (kind: DispositionKind) =>
  ['TransferPermanently', 'DeliverForDisposition', 'KeptByParty'].includes(kind);

/** The ways the owner may have been told that go with a kind (EvidenceStateTerms.OwnerProblem). */
export function ownerNoticesFor(kind: DispositionKind): OwnerNotice[] {
  switch (kind) {
    case 'Sale':
    case 'ConvertToAgencyUse':
      return ['CertifiedMail', 'Newspaper', 'AgencyWebsites', 'AtRelease', 'OwnerUnknownLowValue'];
    case 'DeliverForDisposition':
      return ['AtRelease'];
    case 'Destroy':
      return ['CertifiedMail', 'Newspaper', 'AgencyWebsites'];
    default:
      return [];
  }
}

const servedNotices = (ground: string) => ground === 'SentenceServed' || ground === 'LimitationExpired';
const specimenNotice = (ground: string) => ground === 'SpecimenSentenceServed' || ground === 'SpecimenAcquitted';

/** Which fields the form shows, and so sends, for the kind and what is chosen so far. */
export function termsFields(
  kind: DispositionKind,
  v: (name: string) => string,
  options: { stateTerms: boolean; register: boolean },
): ReadonlySet<string> {
  const fields = new Set(['reason']);
  if (goesToAParty(kind)) fields.add('party');
  if (kind === 'KeptByParty') fields.add('partyReference');
  if (kind === 'Destroy') fields.add('method');
  if (kind === 'Retain') fields.add('reviewOn');
  if (kind === 'ReturnToOwner') fields.add('recipient');
  if (takesAnOrder(kind)) {
    if (options.register) fields.add('order');
    if (options.register && v('order')) fields.add('directs');
    fields.add('orderCourt').add('orderNumber');
    if (kind === 'ReturnToOwner' && v('orderCourt').trim() && v('orderNumber').trim()) fields.add('condition');
  }
  if (!options.stateTerms) return fields;
  if (takesAnOrder(kind) && kind !== 'ReturnToOwner') {
    fields.add('ground');
    if (servedNotices(v('ground'))) fields.add('defendantOn').add('attorneyOn').add('courtOn');
    if (specimenNotice(v('ground'))) fields.add('retentionOn');
  }
  if (ownerNoticesFor(kind).length > 0) {
    fields.add('ownerNotice');
    if (v('ownerNotice') && v('ownerNotice') !== 'OwnerUnknownLowValue') fields.add('ownerNoticeOn');
  }
  if (kind === 'Sale' || kind === 'ConvertToAgencyUse') fields.add('value');
  if (kind === 'Sale') fields.add('saleOn').add('returnNoticeOn');
  if (kind === 'ReturnToOwner') fields.add('contested').add('requestedOn');
  return fields;
}

/** The form's values from the terms in force. */
export function valuesOfTerms(t: DispositionTerms): Record<string, string> {
  const s = t.state;
  const values: Record<string, string | null | undefined> = {
    reason: t.reason,
    party: t.partyCode,
    partyReference: t.partyReference,
    method: t.destructionMethodCode,
    reviewOn: t.reviewOn,
    recipient: t.recipientNameId,
    order: t.courtOrderId,
    directs: t.courtOrderId ? (t.orderDirectsDisposition ? 'yes' : 'no') : '',
    orderCourt: t.orderCourt,
    orderNumber: t.orderNumber,
    condition: t.orderCondition,
    ground: s?.ground,
    defendantOn: s?.defendantNoticeProvedOn,
    attorneyOn: s?.attorneyNoticeMailedOn,
    courtOn: s?.courtNoticeMailedOn,
    retentionOn: s?.retentionNoticeOn,
    ownerNotice: s?.ownerNotice,
    ownerNoticeOn: s?.ownerNoticeOn,
    value: s?.fairMarketValue?.toString(),
    saleOn: s?.saleNoticeOn,
    returnNoticeOn: s?.returnNoticeOn,
    contested: s?.ownershipContested == null ? '' : s.ownershipContested ? 'yes' : 'no',
    requestedOn: s?.returnRequestedOn,
  };
  return Object.fromEntries(Object.entries(values).map(([k, value]) => [k, value ?? '']));
}

/** What the user can be told before the request is sent. */
export function checkTerms(
  kind: DispositionKind,
  fields: ReadonlySet<string>,
  v: (name: string) => string,
  today: string,
): Errors {
  const found: Errors = {};
  const need = (name: string, message: string) => {
    if (fields.has(name) && !v(name).trim()) found[name] = message;
  };
  if (v('reason').trim().length < 5) found.reason = 'Say why, in at least 5 characters.';
  need('party', 'Choose the outside party.');
  need('partyReference', 'Give the party’s own reference for keeping the item.');
  need('method', 'Choose how the items are destroyed.');
  need('recipient', 'Say who the items go back to.');
  need('directs', 'Say whether the order itself directs this.');
  if (kind === 'Retain' && v('reviewOn') && v('reviewOn') <= today)
    found.reviewOn = 'Give a day after today, or leave it blank for a year from now.';
  if (fields.has('orderCourt') && Boolean(v('orderCourt').trim()) !== Boolean(v('orderNumber').trim())) {
    if (v('orderCourt').trim()) found.orderNumber = 'Give the order’s number.';
    else found.orderCourt = 'Give the court whose order it is.';
  }
  need('ownerNoticeOn', 'Give the day the owner was told.');
  if (fields.has('value') && v('value').trim() && !/^\d{1,8}(\.\d{1,2})?$/.test(v('value').trim().replace(/[$,]/g, '')))
    found.value = 'Give the value in dollars and cents.';
  need('retentionOn', 'Give the day the person had notice of how long the specimen is kept.');
  const notices = ['defendantOn', 'attorneyOn', 'courtOn'];
  if (fields.has('defendantOn') && (v('ground') === 'SentenceServed' || notices.some((n) => v(n))))
    for (const n of notices) need(n, 'Give the day of each of the three notices.');
  return found;
}

export function termsBody(fields: ReadonlySet<string>, v: (name: string) => string): TermsRequest {
  const text = (name: string) => (fields.has(name) ? v(name).trim() || null : null);
  const yes = (name: string) => (text(name) === null ? null : v(name) === 'yes');
  const value = text('value');
  const state: StateTerms = {
    ground: text('ground') as ReleaseGround | null,
    defendantNoticeProvedOn: text('defendantOn'),
    attorneyNoticeMailedOn: text('attorneyOn'),
    courtNoticeMailedOn: text('courtOn'),
    retentionNoticeOn: text('retentionOn'),
    ownerNotice: text('ownerNotice') as OwnerNotice | null,
    ownerNoticeOn: text('ownerNoticeOn'),
    fairMarketValue: value === null ? null : Number(value.replace(/[$,]/g, '')),
    saleNoticeOn: text('saleOn'),
    returnNoticeOn: text('returnNoticeOn'),
    returnRequestedOn: text('requestedOn'),
    ownershipContested: yes('contested'),
  };
  return {
    reason: text('reason'),
    partyCode: text('party'),
    partyReference: text('partyReference'),
    destructionMethodCode: text('method'),
    reviewOn: text('reviewOn'),
    recipientNameId: text('recipient'),
    courtOrderId: text('order'),
    orderDirectsDisposition: yes('directs') ?? false,
    orderCourt: text('orderCourt'),
    orderNumber: text('orderNumber'),
    orderCondition: text('condition'),
    state: Object.values(state).some((x) => x !== null) ? state : null,
  };
}
