// One custody act on one item or a batch of them (roadmap 1.11, D5 to D9; POST /api/v1/evidence/custody-events): the act,
// then only the fields it takes, since the server refuses a field an act does not take. Used by the item page (one item, by
// id) and the scan station (the tags scanned). The batch is all or nothing: a refusal names each item refused (D9), which the
// scan station marks. Which acts are offered is the screen's guess from the user's permissions and the item's state; the
// server decides each act's rules, permission and people, and its refusals are shown as they come.
import { Fragment, useId, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import type { AgencySettings } from '../../api/agency';
import { picklistQuery } from '../../api/lookups';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DateTimeField } from '../../components/DateTimeField';
import { ErrorSummary, Form, fieldId } from '../../components/form';
import { SelectField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import {
  EvidencePicklists,
  batchRefusals,
  evidenceKeys,
  locationsQuery,
  peopleQuery,
  recordCustodyEvents,
  type BatchRecorded,
  type BatchRefusal,
  type CustodyEventsRequest,
  type EvidenceItem,
  type EvidenceLocation,
  type ValuesInput,
} from './api';
import { checkActTime, needsOccurrence, occurredAtIso, todayIn, type Occurrence } from './actTime';
import { asFieldErrors, placeServerErrors, problemDetail, without, type Errors } from './formErrors';
import { locationLabel, storageLocationByCode } from './display';
import { weightUnits, type CustodyKind } from './labels';
import styles from './evidence.module.css';

/** The acts a batch records (EvidenceBatchActs.Acts). */
export type BatchKind = Extract<
  CustodyKind,
  | 'Accepted'
  | 'Rejected'
  | 'Resubmitted'
  | 'Moved'
  | 'CheckedOut'
  | 'HandedOver'
  | 'Withdrawn'
  | 'ReturnedFromParty'
  | 'CheckedIn'
  | 'CheckoutExtended'
  | 'ReportedMissing'
  | 'MissingConfirmed'
  | 'Found'
  | 'Recounted'
  | 'Resealed'
>;

/** Each act as a button or a choice reads it. */
export const actLabels: Record<BatchKind, string> = {
  Accepted: 'Accept into storage',
  Rejected: 'Reject (send back)',
  Resubmitted: 'Submit it again',
  Moved: 'Move',
  CheckedOut: 'Check out',
  HandedOver: 'Hand over',
  Withdrawn: 'Withdraw the hand-off',
  ReturnedFromParty: 'Record its return',
  CheckedIn: 'Check in',
  CheckoutExtended: 'Extend the checkout',
  ReportedMissing: 'Report missing',
  MissingConfirmed: 'Confirm missing',
  Found: 'Record it found',
  Recounted: 'Recount it',
  Resealed: 'Repackage or reseal it',
};

/** What each act said once recorded, for the screen's notice. */
export const actDone: Record<BatchKind, string> = {
  Accepted: 'accepted into storage',
  Rejected: 'sent back to its submitter',
  Resubmitted: 'submitted again',
  Moved: 'moved',
  CheckedOut: 'checked out',
  HandedOver: 'handed over',
  Withdrawn: 'back where it was: the hand-off is withdrawn',
  ReturnedFromParty: 'returned from the outside party',
  CheckedIn: 'checked in',
  CheckoutExtended: 'given a new due date',
  ReportedMissing: 'reported missing: a second person confirms it',
  MissingConfirmed: 'confirmed missing',
  Found: 'recorded found',
  Recounted: 'recounted: the new count stands once the witness confirms it',
  Resealed: 'repackaged or resealed: the change stands once the witness confirms it',
};

/** The permission each act needs (EvidenceBatchActs.Acts); the scan station offers only those the user holds. */
export const actPermission: Record<BatchKind, string> = {
  Accepted: Permissions.evidenceCustody,
  Rejected: Permissions.evidenceCustody,
  Resubmitted: Permissions.evidenceIntake,
  Moved: Permissions.evidenceCustody,
  CheckedOut: Permissions.evidenceCustody,
  HandedOver: Permissions.evidenceIntake,
  Withdrawn: Permissions.evidenceIntake,
  ReturnedFromParty: Permissions.evidenceIntake,
  CheckedIn: Permissions.evidenceCustody,
  CheckoutExtended: Permissions.evidenceCustody,
  ReportedMissing: Permissions.evidenceCustody,
  MissingConfirmed: Permissions.evidenceApproveDisposition,
  Found: Permissions.evidenceCustody,
  Recounted: Permissions.evidenceCustody,
  Resealed: Permissions.evidenceCustody,
};

const intoStorage: BatchKind[] = ['Accepted', 'Moved', 'CheckedIn', 'Found'];
const withSeal: BatchKind[] = ['Accepted', 'CheckedIn'];
/** A custodian's change of an item's values, which its witness confirms (D4): the counts, or the packaging and seal. */
const changesValues: BatchKind[] = ['Recounted', 'Resealed'];
const reasonRequired: BatchKind[] = ['Rejected', 'ReportedMissing'];

type GoesTo = '' | 'me' | 'user' | 'party';

export interface CustodyActFormProps {
  /** The acts offered, the first chosen first; one act shows no choice. */
  kinds: BatchKind[];
  /** The items: by id (an item's page) or by tag (the scan station). */
  target: { itemIds: string[] } | { tags: string[] };
  /** The one item acted on, for a resubmission's values. */
  item?: EvidenceItem | undefined;
  /** The act is recorded as happening now, and no time is asked for: the server takes none on an item under a legal hold. */
  isRecordedAsNow?: boolean | undefined;
  /** Added under "When it happened", where the time is asked for and one of the items takes none. */
  whenNote?: string | undefined;
  /** A location label scanned elsewhere (the scan station's tag field), chosen here when the act takes a location. */
  scannedLocation?: { code: string; at: number } | undefined;
  settings: AgencySettings;
  onRecorded: (result: BatchRecorded, kind: BatchKind, sent: CustodyEventsRequest) => void | Promise<void>;
  /** A refused batch's items, for a screen that marks them; without it the refusal is shown here. */
  onRefused?: ((refusals: BatchRefusal[]) => void) | undefined;
  onCancel?: (() => void) | undefined;
  /** The form's accessible name. */
  label: string;
  /** Why the target cannot be acted on yet (no tag scanned), said in the summary instead of sending. */
  targetError?: string | undefined;
  /** The submit button's words for an act, where the screen says more (the scan station counts the tags). */
  submitLabel?: ((kind: BatchKind) => string) | undefined;
}

export function CustodyActForm({
  kinds,
  target,
  item,
  isRecordedAsNow = false,
  whenNote,
  scannedLocation,
  settings,
  onRecorded,
  onRefused,
  onCancel,
  label,
  targetError,
  submitLabel,
}: CustodyActFormProps) {
  const formId = useId().replace(/:/g, '');
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  const zone = settings.timeZoneId;
  const [kind, setKind] = useState<BatchKind | undefined>(kinds[0]);
  // A resubmission starts from the item's values, which the submitter confirms or corrects.
  // An acceptance of one item confirms or corrects its values (D4), so it starts from them, as a resubmission does.
  const countsValues = (k: BatchKind | undefined) =>
    k === 'Resubmitted' ||
    (k !== undefined && changesValues.includes(k)) ||
    (k === 'Accepted' && Boolean(item) && 'itemIds' in target && target.itemIds.length === 1);
  const startValues = (k: BatchKind | undefined): Record<string, string> =>
    countsValues(k) && item ? valuesOf(item) : {};
  const [v, setV] = useState<Record<string, string>>(() => startValues(kinds[0]));
  const [occurrence, setOccurrence] = useState<Occurrence>('');
  const [errors, setErrors] = useState<Errors>({});
  const [other, setOther] = useState<string[]>([]);
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const [submitCount, setSubmitCount] = useState(0);
  // Each act recorded starts the fields afresh (a select keeps what it showed otherwise).
  const [round, setRound] = useState(0);
  const set = (name: string, value: string) => {
    setV((prev) => ({ ...prev, [name]: value }));
    setErrors((prev) => without(prev, name));
  };
  const start = startValues(kind);
  useReportUnsaved(Object.entries(v).some(([name, x]) => x.trim() !== '' && x !== (start[name] ?? '')));

  const canReadPicklists = hasPermission(user, Permissions.picklistRead);
  const locations = useQuery(locationsQuery);
  const people = useQuery({
    ...peopleQuery,
    enabled: kind !== undefined && ['HandedOver', 'CheckedOut', 'Resubmitted', ...changesValues].includes(kind),
  });
  const goesToParty = (kind === 'CheckedOut' || kind === 'HandedOver') && v.goesTo === 'party';
  const parties = useQuery({ ...picklistQuery(EvidencePicklists.party), enabled: canReadPicklists && goesToParty });
  const purposes = useQuery({
    ...picklistQuery(EvidencePicklists.purpose),
    enabled: canReadPicklists && (kind === 'CheckedOut' || goesToParty),
  });
  const packaging = useQuery({
    ...picklistQuery(EvidencePicklists.packaging),
    enabled: canReadPicklists && countsValues(kind),
  });

  // A location label scanned at the scan station chooses the location, when it is one of the agency's: each scan once, by
  // when it was scanned, as soon as the locations are read.
  const [appliedScan, setAppliedScan] = useState<number>();
  if (scannedLocation && locations.data && scannedLocation.at !== appliedScan) {
    setAppliedScan(scannedLocation.at);
    const scanned = storageLocationByCode(locations.data, scannedLocation.code);
    // A refused label clears the choice, so the act is never recorded into a place the last scan did not name.
    setV((prev) => ({ ...prev, location: scanned.location?.id ?? '' }));
    setErrors((prev) => (scanned.problem ? { ...prev, location: scanned.problem } : without(prev, 'location')));
  }

  const storage = (locations.data ?? []).filter((l) => !l.isTemporary && l.isActive);
  const dropLockers = (locations.data ?? []).filter((l) => l.isTemporary && l.isActive);
  const locationOptions = (list: EvidenceLocation[]) =>
    list.map((l) => ({ id: l.id, label: locationLabel(l, locations.data ?? []) }));
  const peopleOptions = (custodiansOnly: boolean) =>
    (people.data ?? []).filter((p) => !custodiansOnly || p.isCustodian).map((p) => ({ id: p.userId, label: p.name }));
  const pick = (items: { value: string; label: string }[] | undefined) =>
    (items ?? []).map((i) => ({ id: i.value, label: i.label }));

  const blank = (s: string | undefined) => !s || s.trim() === '';
  const text = (s: string | undefined) => (blank(s) ? null : (s as string).trim());

  /** The screen's own checks: what a person benefits from hearing first. The server checks all of it. */
  const check = (k: BatchKind): Errors => {
    const e: Errors = {};
    if (intoStorage.includes(k) && blank(v.location)) e.location = 'Choose the storage location.';
    if (withSeal.includes(k) && blank(v.sealIntact)) e.sealIntact = 'Say whether the seal was intact.';
    if (k === 'CheckedOut' || k === 'HandedOver') {
      if (blank(v.goesTo)) e.goesTo = 'Choose who it goes to.';
      if (v.goesTo === 'user' && blank(v.user)) e.user = 'Choose the person it goes to.';
      if (v.goesTo === 'party') {
        if (blank(v.party)) e.party = 'Choose the outside party.';
        if (blank(v.personName)) e.personName = 'Name the person receiving it.';
      }
      if (k === 'CheckedOut' && blank(v.purpose)) e.purpose = 'Choose the purpose of the checkout.';
      if ((k === 'CheckedOut' || v.goesTo === 'party') && blank(v.due)) e.due = 'Give the date it is due back.';
    }
    if (k === 'CheckoutExtended' && blank(v.due)) e.due = 'Give the new due date.';
    if (k === 'Accepted' && countsValues(k)) checkValues(v, e);
    // Only an act that sends a due date checks it, against the day it went out (the entered time's day, or today), as the
    // server does: a late entry may be due back before today.
    const takesDue =
      k === 'CheckoutExtended' ||
      ((k === 'CheckedOut' || k === 'HandedOver') && (k === 'CheckedOut' || v.goesTo === 'party'));
    const wentOut = /^\d{4}-\d{2}-\d{2}/.test(v.when ?? '') ? (v.when ?? '').slice(0, 10) : todayIn(zone);
    if (takesDue && !blank(v.due) && (v.due ?? '') < wentOut)
      e.due = 'The due date cannot be before the day it went out.';
    if (reasonRequired.includes(k) && blank(v.reason))
      e.reason = k === 'Rejected' ? 'Say why it is sent back.' : 'Say where it was expected.';
    if (k === 'Resubmitted') {
      if (blank(v.dropOff)) e.dropOff = 'Choose where it goes.';
      if (v.dropOff === 'locker' && blank(v.locker)) e.locker = 'Choose the drop locker.';
      if (v.dropOff === 'custodian' && blank(v.custodian)) e.custodian = 'Choose the custodian.';
      checkValues(v, e);
    }
    if (changesValues.includes(k)) {
      checkValues(v, e);
      if (blank(v.witness)) e.witness = 'Name the second person who confirms it.';
      if (Object.keys(e).length === 0 && item && sameValues(v, valuesOf(item)))
        e[k === 'Recounted' ? 'quantity' : 'seal'] = 'Nothing is changed yet: enter what you found.';
    }
    const time = checkActTime(v.when ?? '', occurrence, v.reason ?? '', zone, settings);
    if (time && !e[time.field]) e[time.field] = time.message;
    return e;
  };

  const body = (k: BatchKind): CustodyEventsRequest => {
    const b: CustodyEventsRequest = {
      kind: k,
      ...('tags' in target ? { tags: target.tags } : { itemIds: target.itemIds }),
      reason: text(v.reason),
      occurredAt: occurredAtIso(v.when ?? '', occurrence, zone, settings) ?? null,
    };
    if (intoStorage.includes(k)) b.locationId = v.location;
    if (withSeal.includes(k)) b.sealIntact = v.sealIntact === 'intact';
    // Sent only when the custodian found them different: otherwise the server keeps the values as submitted.
    if (k === 'Accepted' && countsValues(k) && item) {
      if (!sameValues(v, valuesOf(item))) b.values = valuesBody(v);
    }
    if (changesValues.includes(k)) {
      b.values = valuesBody(v);
      b.witnessUserId = text(v.witness);
    }
    if (k === 'CheckedOut' || k === 'HandedOver') {
      if (v.goesTo === 'me') b.userId = user.userId;
      if (v.goesTo === 'user') b.userId = v.user;
      if (v.goesTo === 'party') {
        b.party = {
          partyCode: v.party ?? '',
          personName: (v.personName ?? '').trim(),
          personNumber: text(v.personNumber),
        };
        b.externalReference = text(v.reference);
      }
      if (k === 'CheckedOut' || v.goesTo === 'party') {
        b.dueOn = v.due;
        b.purposeCode = text(v.purpose);
      }
    }
    if (k === 'CheckoutExtended') b.dueOn = v.due;
    if (k === 'Resubmitted') {
      if (v.dropOff === 'locker') b.locationId = v.locker;
      else b.userId = v.custodian;
      b.witnessUserId = text(v.witness);
      b.values = valuesBody(v);
    }
    return b;
  };

  // The server's property names (the last segment, lower-cased) and its rule codes, on the form's fields.
  const fieldFor = (key: string): string | undefined =>
    ({
      locationid: kind === 'Resubmitted' ? 'locker' : 'location',
      userid: kind === 'Resubmitted' ? 'custodian' : v.goesTo === 'user' ? 'user' : 'goesTo',
      partycode: 'party',
      party: 'party',
      personname: 'personName',
      personnumber: 'personNumber',
      purposecode: 'purpose',
      dueon: 'due',
      externalreference: 'reference',
      sealintact: 'sealIntact',
      quantity: 'quantity',
      packagingcode: 'packaging',
      sealnumber: 'seal',
      currencyamount: 'amount',
      grossweight: 'weight',
      weightunit: 'unit',
      witnessuserid: 'witness',
      occurredatutc: 'when',
      occurredat: 'when',
      reason: 'reason',
    })[key];

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (!kind) return;
    setProblem(undefined);
    setOther([]);
    // The marks of an earlier refusal go with the attempt they belonged to.
    onRefused?.([]);
    const found = check(kind);
    setErrors(found);
    setOther(targetError ? [targetError] : []);
    setSubmitCount((n) => n + 1);
    if (targetError || Object.keys(found).length > 0) return;
    setBusy(true);
    try {
      const sent = body(kind);
      const result = await recordCustodyEvents(sent);
      // A tag's lookup goes stale without a fetch: the scan station clears its list next, so fetching each scanned tag
      // again would be thrown away, and a later scan of the tag fetches it afresh.
      void queryClient.invalidateQueries({ queryKey: evidenceKeys.byTagAll, refetchType: 'none' });
      await queryClient.invalidateQueries({ queryKey: evidenceKeys.all, predicate: (q) => q.queryKey[1] !== 'tag' });
      setV(startValues(kind));
      setOccurrence('');
      setRound((n) => n + 1);
      await onRecorded(result, kind, sent);
    } catch (e) {
      const refusals = batchRefusals(e);
      if (refusals && onRefused) {
        onRefused(refusals);
        setProblem(e);
        return;
      }
      const person = kind === 'Resubmitted' ? 'custodian' : 'user';
      const otherCodeFields: Record<string, string> = {
        'evidence.submit.self': person,
        'evidence.party': 'party',
        'evidence.checkout.purpose': 'purpose',
        'evidence.due': 'due',
        'evidence.extend.due': 'due',
        'evidence.location.inactive': kind === 'Resubmitted' ? 'locker' : 'location',
        'evidence.submit.storage': 'locker',
        'evidence.values': 'quantity',
        'evidence.packaging': 'packaging',
        'evidence.seal': 'seal',
        'evidence.amount': 'amount',
        'evidence.weight': 'weight',
        'evidence.weight-unit': 'unit',
        'evidence.witness.required': 'witness',
        'evidence.witness.self': 'witness',
        'evidence.reason-required': 'reason',
        'evidence.occurred-order': 'when',
      };
      // A refusal of a person the act names is about whoever it names: its words name the witness when it is them.
      const codeFields = (message: string | undefined): Record<string, string> => {
        const named = /\bwitness\b/i.test(message ?? '') ? 'witness' : person;
        return {
          'evidence.person': named,
          'evidence.person.unknown': named,
          'evidence.person.inactive': named,
          'evidence.person.self': named,
          'evidence.person.cannot-act': named,
          ...otherCodeFields,
        };
      };
      // One item refused (an item's page): its rule's words on the field they are about, where there is one.
      const single = refusals?.length === 1 ? refusals[0] : undefined;
      const singleField = single ? codeFields(single.message)[single.code] : undefined;
      const placed =
        single && singleField
          ? { errors: { [singleField]: single.message }, other: [] }
          : placeServerErrors(e, fieldFor, codeFields(problemDetail(e)));
      if (placed) {
        setErrors(placed.errors);
        setOther(placed.other);
      } else setProblem(e);
    } finally {
      setBusy(false);
    }
  };

  const labels: Record<string, string> = {
    location: 'Storage location',
    sealIntact: 'Seal',
    goesTo: 'Goes to',
    user: 'Person it goes to',
    party: 'Outside party',
    personName: 'Person receiving it',
    personNumber: 'Their badge or ID number',
    purpose: 'Purpose',
    due: 'Due back',
    reference: 'Their reference',
    reason: 'Reason',
    when: 'When it happened',
    whenChoice: 'Which time',
    dropOff: 'Where it goes',
    locker: 'Drop locker',
    custodian: 'Custodian',
    witness: 'Witness',
    quantity: 'Pieces',
    packaging: 'Packaging',
    seal: 'Seal number',
    amount: 'Amount counted',
    weight: 'Gross weight',
    unit: 'Weight unit',
  };
  const id = (name: string) => fieldId(formId, name);
  const k = kind;

  return (
    <Form id={formId} label={label} onSubmit={(e) => void submit(e)} className={styles.actForm}>
      <ErrorSummary
        formId={formId}
        errors={asFieldErrors(errors)}
        labels={labels}
        other={other}
        submitCount={submitCount}
      />
      {/* Announced (an alert) and naming every refused tag, also when the list marks them. */}
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Nothing was recorded" onDismiss={() => setProblem(undefined)} />
      )}
      <div key={round} className={styles.actFields}>
        {kinds.length > 1 && (
          <SelectField
            label="Act"
            isRequired
            options={kinds.map((x) => ({ id: x, label: actLabels[x] }))}
            selectedKey={kind}
            onSelectionChange={(key) => {
              setKind(key as BatchKind);
              // Another act starts afresh but for what every act shares (when it happened, a scanned location): a
              // value only the last act showed (who it went to, its reason) is never sent with this one.
              setV((prev) => ({
                ...startValues(key as BatchKind),
                ...(prev.when ? { when: prev.when } : {}),
                ...(prev.location ? { location: prev.location } : {}),
              }));
              setErrors({});
              setOther([]);
            }}
          />
        )}
        {/* Each act's own fields start afresh with it: a select shows only what the act holds, never the last act's choice. */}
        <Fragment key={k ?? ''}>
          {k && intoStorage.includes(k) && (
            <SelectField
              id={id('location')}
              label="Storage location"
              isRequired
              help="Choose it, or scan its label (LOC: and its code) into the tag field."
              options={locationOptions(storage)}
              selectedKey={v.location}
              onSelectionChange={(key) => set('location', key)}
              placeholder={locations.isLoading ? 'Loading the locations…' : 'Choose a location'}
              error={errors.location}
            />
          )}
          {k && withSeal.includes(k) && (
            <SelectField
              id={id('sealIntact')}
              label="Seal"
              isRequired
              options={[
                { id: 'intact', label: 'Intact' },
                { id: 'broken', label: 'Broken, missing or not sealed' },
              ]}
              selectedKey={v.sealIntact}
              onSelectionChange={(key) => set('sealIntact', key)}
              placeholder="Say whether it was intact"
              error={errors.sealIntact}
            />
          )}
          {k === 'Accepted' && countsValues(k) && (
            <ValuesFields
              id={id}
              v={v}
              set={set}
              errors={errors}
              packaging={pick(packaging.data)}
              canReadPicklists={canReadPicklists}
              legend="What you find (as submitted: correct what differs)"
            />
          )}
          {k && changesValues.includes(k) && (
            <>
              <ValuesFields
                id={id}
                v={v}
                set={set}
                errors={errors}
                packaging={pick(packaging.data)}
                canReadPicklists={canReadPicklists}
                legend={k === 'Recounted' ? 'What you count' : 'How it is packaged now'}
                show={k === 'Recounted' ? 'counts' : 'packaging'}
              />
              <SelectField
                id={id('witness')}
                label="Witness"
                isRequired
                help="A second person present, who confirms it in their own session. The change stands once they do."
                options={peopleOptions(false)}
                selectedKey={v.witness}
                onSelectionChange={(key) => set('witness', key)}
                placeholder={people.isLoading ? 'Loading…' : 'Choose the witness'}
                error={errors.witness}
              />
            </>
          )}
          {(k === 'CheckedOut' || k === 'HandedOver') && (
            <>
              <SelectField
                id={id('goesTo')}
                label="Goes to"
                isRequired
                options={[
                  ...(k === 'CheckedOut' ? [{ id: 'me', label: 'Me' }] : []),
                  { id: 'user', label: 'Another user of the agency' },
                  { id: 'party', label: 'An outside party (a laboratory, a court)' },
                ]}
                selectedKey={v.goesTo}
                onSelectionChange={(key) => set('goesTo', key as GoesTo)}
                placeholder="Choose who it goes to"
                error={errors.goesTo}
              />
              {v.goesTo === 'user' && (
                <SelectField
                  id={id('user')}
                  label="Person it goes to"
                  isRequired
                  help="They record receiving it in their own session."
                  options={peopleOptions(false)}
                  selectedKey={v.user}
                  onSelectionChange={(key) => set('user', key)}
                  placeholder={people.isLoading ? 'Loading…' : 'Choose a person'}
                  error={errors.user}
                />
              )}
              {v.goesTo === 'party' && (
                <>
                  <SelectField
                    id={id('party')}
                    label="Outside party"
                    isRequired
                    options={pick(parties.data)}
                    selectedKey={v.party}
                    onSelectionChange={(key) => set('party', key)}
                    placeholder="Choose the party"
                    error={errors.party}
                  />
                  <TextField
                    id={id('personName')}
                    label="Person receiving it"
                    isRequired
                    autoCapitalize="words"
                    value={v.personName ?? ''}
                    onChange={(x) => set('personName', x)}
                    maxLength={150}
                    error={errors.personName}
                  />
                  <TextField
                    id={id('personNumber')}
                    label="Their badge or ID number"
                    value={v.personNumber ?? ''}
                    onChange={(x) => set('personNumber', x)}
                    maxLength={30}
                    spellCheck={false}
                    error={errors.personNumber}
                  />
                  <TextField
                    id={id('reference')}
                    label="Their reference"
                    help="The laboratory's or court's own number for it, if any."
                    value={v.reference ?? ''}
                    onChange={(x) => set('reference', x)}
                    maxLength={50}
                    spellCheck={false}
                    error={errors.reference}
                  />
                </>
              )}
              {(k === 'CheckedOut' || v.goesTo === 'party') && (
                <>
                  <SelectField
                    id={id('purpose')}
                    label="Purpose"
                    isRequired={k === 'CheckedOut'}
                    options={pick(purposes.data)}
                    selectedKey={v.purpose}
                    onSelectionChange={(key) => set('purpose', key)}
                    placeholder="Choose the purpose"
                    error={errors.purpose}
                  />
                  <TextField
                    id={id('due')}
                    label="Due back"
                    type="date"
                    isRequired
                    value={v.due ?? ''}
                    onChange={(x) => set('due', x)}
                    error={errors.due}
                  />
                </>
              )}
              {k === 'HandedOver' && v.goesTo === 'user' && (
                <p className={styles.muted}>A hand-over to another user keeps the checkout’s purpose and due date.</p>
              )}
            </>
          )}
          {k === 'CheckoutExtended' && (
            <TextField
              id={id('due')}
              label="New due date"
              type="date"
              isRequired
              value={v.due ?? ''}
              onChange={(x) => set('due', x)}
              error={errors.due}
            />
          )}
          {k === 'Resubmitted' && (
            <>
              <SelectField
                id={id('dropOff')}
                label="Where it goes"
                isRequired
                options={[
                  { id: 'locker', label: 'Into a drop locker' },
                  { id: 'custodian', label: 'Handed to a custodian' },
                ]}
                selectedKey={v.dropOff}
                onSelectionChange={(key) => set('dropOff', key)}
                placeholder="Choose where it goes"
                error={errors.dropOff}
              />
              {v.dropOff === 'locker' && (
                <SelectField
                  id={id('locker')}
                  label="Drop locker"
                  isRequired
                  options={locationOptions(dropLockers)}
                  selectedKey={v.locker}
                  onSelectionChange={(key) => set('locker', key)}
                  placeholder="Choose the drop locker"
                  error={errors.locker}
                />
              )}
              {v.dropOff === 'custodian' && (
                <SelectField
                  id={id('custodian')}
                  label="Custodian"
                  isRequired
                  options={peopleOptions(true)}
                  selectedKey={v.custodian}
                  onSelectionChange={(key) => set('custodian', key)}
                  placeholder="Choose the custodian"
                  error={errors.custodian}
                />
              )}
              <ValuesFields
                id={id}
                v={v}
                set={set}
                errors={errors}
                packaging={pick(packaging.data)}
                canReadPicklists={canReadPicklists}
              />
              <SelectField
                id={id('witness')}
                label="Witness"
                help="A second person present, who confirms it in their own session. Your agency has some classes witnessed (by default drugs and currency)."
                options={[{ id: '', label: 'No witness' }, ...peopleOptions(false)]}
                selectedKey={v.witness ?? ''}
                onSelectionChange={(key) => set('witness', key)}
                error={errors.witness}
              />
            </>
          )}
          {k && (
            <>
              <TextField
                id={id('reason')}
                label="Reason"
                isRequired={reasonRequired.includes(k)}
                description={
                  k === 'Rejected'
                    ? 'Why it is sent back: the submitter reads it.'
                    : k === 'ReportedMissing'
                      ? 'Where it was expected, and what was searched.'
                      : isRecordedAsNow
                        ? undefined
                        : 'Needed for an act recorded more than 15 minutes after it happened.'
                }
                multiline
                rows={2}
                value={v.reason ?? ''}
                onChange={(x) => set('reason', x)}
                maxLength={500}
                error={errors.reason}
              />
              {!isRecordedAsNow && (
                <DateTimeField
                  id={id('when')}
                  label="When it happened"
                  description={`Leave blank for now. In ${zone}.${whenNote ? ` ${whenNote}` : ''}`}
                  value={v.when ?? ''}
                  onChange={(x) => {
                    set('when', x);
                    setOccurrence('');
                  }}
                  timeZone={zone}
                  error={errors.when}
                />
              )}
              {needsOccurrence(v.when ?? '', zone, settings) && (
                <SelectField
                  // A new time asks afresh which of the repeated hour's two it was.
                  key={v.when ?? ''}
                  id={id('whenChoice')}
                  label="Which time"
                  isRequired
                  description="The clocks went back that night, so that time happened twice."
                  options={[
                    { id: 'earlier', label: 'The first time (daylight saving time)' },
                    { id: 'later', label: 'The second time (standard time)' },
                  ]}
                  selectedKey={occurrence || undefined}
                  onSelectionChange={(key) => setOccurrence(key as Occurrence)}
                  error={errors.whenChoice}
                />
              )}
            </>
          )}
        </Fragment>
      </div>
      <div className={styles.formActions}>
        <Button type="submit" variant="primary" isDisabled={!k || busy} isPending={busy}>
          {k ? (submitLabel?.(k) ?? actLabels[k]) : 'Record'}
        </Button>
        {onCancel && (
          <Button variant="quiet" onPress={onCancel} isDisabled={busy}>
            Cancel
          </Button>
        )}
      </div>
    </Form>
  );
}

/** An item's values as the form's fields hold them. */
export function valuesOf(
  item: Pick<
    EvidenceItem,
    'quantity' | 'packagingCode' | 'sealNumber' | 'currencyAmount' | 'grossWeight' | 'weightUnit'
  >,
) {
  return {
    quantity: String(item.quantity),
    packaging: item.packagingCode ?? '',
    seal: item.sealNumber ?? '',
    amount: item.currencyAmount != null ? String(item.currencyAmount) : '',
    weight: item.grossWeight != null ? String(item.grossWeight) : '',
    unit: item.weightUnit ?? '',
  };
}

const blankText = (s: string | undefined) => !s || s.trim() === '';
const amountPattern = /^\d{1,8}(\.\d{1,2})?$/;
const weightPattern = /^\d{1,9}(\.\d{1,3})?$/;

/** The values' own checks (the server checks them again, with the class's rules: an amount for currency, a weight for drugs). */
export function checkValues(v: Record<string, string>, e: Errors) {
  if (!/^\d{1,6}$/.test(v.quantity?.trim() ?? '') || Number(v.quantity) < 1)
    e.quantity = 'Enter how many pieces (1 to 999999).';
  if (!blankText(v.amount) && !amountPattern.test((v.amount ?? '').trim().replace(/^\$/, '').replace(/,/g, '')))
    e.amount = 'Enter the amount in dollars, such as 1250.00.';
  if (!blankText(v.weight)) {
    if (!weightPattern.test((v.weight ?? '').trim()) || Number(v.weight) <= 0)
      e.weight = 'Enter the weight as a number, such as 12.5.';
    if (blankText(v.unit)) e.unit = 'Choose the weight unit.';
  }
}

/** The values as the server takes them. */
export function valuesBody(v: Record<string, string>): ValuesInput {
  const text = (s: string | undefined) => (blankText(s) ? null : (s as string).trim());
  return {
    quantity: Number(v.quantity),
    packagingCode: text(v.packaging),
    sealNumber: text(v.seal),
    currencyAmount: blankText(v.amount) ? null : Number((v.amount ?? '').trim().replace(/^\$/, '').replace(/,/g, '')),
    grossWeight: blankText(v.weight) ? null : Number((v.weight ?? '').trim()),
    weightUnit: blankText(v.weight) ? null : text(v.unit),
  };
}

/** Whether two sets of fields say the same of an item, as the server would take them. */
const sameValues = (a: Record<string, string>, b: Record<string, string>) =>
  JSON.stringify(valuesBody(a)) === JSON.stringify(valuesBody(b));

/**
 * The values of one item: pieces, packaging, seal, a counted amount (currency only) and a gross weight (drugs only); or only the
 * counts, or only the packaging and seal, as a recount and a reseal each change.
 */
export function ValuesFields({
  id,
  v,
  set,
  errors,
  packaging,
  canReadPicklists,
  legend = 'What it is packaged as',
  show = 'all',
}: {
  id: (name: string) => string;
  v: Record<string, string>;
  set: (name: string, value: string) => void;
  errors: Errors;
  packaging: { id: string; label: string }[];
  canReadPicklists: boolean;
  legend?: string;
  show?: 'all' | 'counts' | 'packaging';
}) {
  const counts = show !== 'packaging';
  const packed = show !== 'counts';
  return (
    <fieldset className={styles.fieldset}>
      <legend>{legend}</legend>
      {counts && (
        <TextField
          id={id('quantity')}
          label="Pieces"
          isRequired
          inputMode="numeric"
          value={v.quantity ?? ''}
          onChange={(x) => set('quantity', x)}
          maxLength={6}
          error={errors.quantity}
        />
      )}
      {packed && canReadPicklists && (
        <SelectField
          id={id('packaging')}
          label="Packaging"
          options={[{ id: '', label: 'Not recorded' }, ...packaging]}
          selectedKey={v.packaging ?? ''}
          onSelectionChange={(key) => set('packaging', key)}
          error={errors.packaging}
        />
      )}
      {packed && (
        <TextField
          id={id('seal')}
          label="Seal number"
          value={v.seal ?? ''}
          onChange={(x) => set('seal', x)}
          maxLength={30}
          spellCheck={false}
          autoCapitalize="characters"
          error={errors.seal}
        />
      )}
      {counts && (
        <>
          <TextField
            id={id('amount')}
            label="Amount counted"
            help="Currency only: the amount counted, in dollars."
            inputMode="decimal"
            value={v.amount ?? ''}
            onChange={(x) => set('amount', x)}
            maxLength={20}
            error={errors.amount}
          />
          <TextField
            id={id('weight')}
            label="Gross weight"
            help="Drugs only: the weight with the packaging."
            inputMode="decimal"
            value={v.weight ?? ''}
            onChange={(x) => set('weight', x)}
            maxLength={20}
            error={errors.weight}
          />
        </>
      )}
      {counts && (v.weight ?? '').trim() !== '' && (
        <SelectField
          id={id('unit')}
          label="Weight unit"
          isRequired
          options={weightUnits}
          selectedKey={v.unit || undefined}
          onSelectionChange={(key) => set('unit', key)}
          placeholder="Choose the unit"
          error={errors.unit}
        />
      )}
    </fieldset>
  );
}
