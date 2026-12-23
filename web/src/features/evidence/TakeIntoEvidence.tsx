// "Take into evidence" on a report's Property card (roadmap 1.11, D1 to D5; POST /api/v1/evidence): the officer submits the
// item into a drop locker or to a named custodian, with its category, reason, values and, where the class needs one, a
// witness who confirms in their own session. The tag is generated, or under the agency's pre-printed tag setting typed from
// the bag. Once the item is held, the entry shows its tag instead of the button. The server decides every rule (the class's
// witness, the state's seizure basis and pawnshop flag, the entry's role, an item already held) and the form shows its words.
import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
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
  evidenceKeys,
  locationsQuery,
  peopleQuery,
  reportEvidenceQuery,
  takeIntoEvidence,
  type EvidenceListItem,
  type TakenIn,
} from './api';
import { checkActTime, needsOccurrence, occurredAtIso, type Occurrence } from './actTime';
import { locationLabel } from './display';
import { ValuesFields, checkValues, valuesBody } from './CustodyActForm';
import { ItemLabelsButton } from './EvidencePrints';
import { asFieldErrors, placeServerErrors, without, type Errors } from './formErrors';
import {
  reasonLabels,
  reasons,
  seizureBasisLabels,
  statusLabels,
  type CustodyReason,
  type SeizureBasis,
} from './labels';
import { TagField } from './TagField';
import styles from './evidence.module.css';

/**
 * The items a report has taken into evidence that the user may see, by the report's item number (an item on the report in
 * several roles has one number): the one held, or else the latest disposed of. Nothing is asked without evidence.read.
 */
export function useReportEvidence(ownerType: string, ownerId: string) {
  const user = useCurrentUser();
  const canRead = hasPermission(user, Permissions.evidenceRead);
  const { data, isPending } = useQuery({ ...reportEvidenceQuery(ownerType, ownerId), enabled: canRead });
  const byNumber = new Map<number, EvidenceListItem>();
  for (const item of data?.items ?? []) {
    if (item.reportItemNumber == null) continue;
    const seen = byNumber.get(item.reportItemNumber);
    if (!seen || (seen.status === 'Disposed' && item.status !== 'Disposed')) byNumber.set(item.reportItemNumber, item);
  }
  // A failed read is not loading: the action is offered, and the server refuses an item already held, in its words.
  return { byNumber, isLoading: canRead && isPending };
}

/**
 * The entry's evidence tag, with its state and a link to the item's page; while it waits to be accepted, its label too, which the
 * officer puts on the bag.
 */
export function EvidenceTagLine({ item }: { item: EvidenceListItem }) {
  const user = useCurrentUser();
  return (
    <>
      <p className={styles.tagLine}>
        <span>In evidence: </span>
        <Link to="/evidence/$evidenceId" params={{ evidenceId: item.id }} className={styles.mono}>
          tag {item.tagNumber}
        </Link>
        <span className={styles.muted}> ({statusLabels[item.status]})</span>
      </p>
      {item.status === 'Submitted' && <ItemLabelsButton user={user} tags={[item.tagNumber]} />}
    </>
  );
}

export interface TakeIntoEvidenceFormProps {
  ownerType: 'Incident' | 'Arrest' | 'Citation';
  ownerId: string;
  /** The report's property entry: its id (the involvement), item number and title as the card shows them. */
  entry: { involvementId: string; itemNumber: number; title: string };
  settings: AgencySettings;
  onCancel: () => void;
  onTaken: (taken: TakenIn) => void | Promise<void>;
}

type SubmitInto = '' | 'locker' | 'custodian';

export function TakeIntoEvidenceForm({
  ownerType,
  ownerId,
  entry,
  settings,
  onCancel,
  onTaken,
}: TakeIntoEvidenceFormProps) {
  const formId = `evidence-intake-${useId().replace(/:/g, '')}`;
  const queryClient = useQueryClient();
  const zone = settings.timeZoneId;
  const [v, setV] = useState<Record<string, string>>({ quantity: '1' });
  const [occurrence, setOccurrence] = useState<Occurrence>('');
  const [errors, setErrors] = useState<Errors>({});
  const [other, setOther] = useState<string[]>([]);
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const [submitCount, setSubmitCount] = useState(0);
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus(), []);
  const set = (name: string, value: string) => {
    setV((prev) => ({ ...prev, [name]: value }));
    setErrors((prev) => without(prev, name));
  };
  // Opening the form is not input; anything chosen or typed is.
  useReportUnsaved(Object.entries(v).some(([name, x]) => (name === 'quantity' ? x !== '1' : x.trim() !== '')));

  const categories = useQuery(picklistQuery(EvidencePicklists.category));
  const packaging = useQuery(picklistQuery(EvidencePicklists.packaging));
  const locations = useQuery(locationsQuery);
  const people = useQuery(peopleQuery);
  const pick = (items: { value: string; label: string }[] | undefined) =>
    (items ?? []).map((i) => ({ id: i.value, label: i.label }));
  const lockers = (locations.data ?? [])
    .filter((l) => l.isTemporary && l.isActive)
    .map((l) => ({ id: l.id, label: locationLabel(l, locations.data ?? []) }));
  const custodians = (people.data ?? []).filter((p) => p.isCustodian).map((p) => ({ id: p.userId, label: p.name }));
  const witnesses = (people.data ?? []).map((p) => ({ id: p.userId, label: p.name }));
  const bases = settings.evidenceSeizureBases as SeizureBasis[];

  const blank = (s: string | undefined) => !s || s.trim() === '';
  const text = (s: string | undefined) => (blank(s) ? null : (s as string).trim());

  const check = (): Errors => {
    const e: Errors = {};
    if (blank(v.reasonCode)) e.custodyReason = 'Choose why the agency holds it.';
    if (blank(v.category)) e.category = 'Choose the category.';
    checkValues(v, e);
    if (blank(v.into)) e.into = 'Choose where it goes.';
    if (v.into === 'locker' && blank(v.locker)) e.locker = 'Choose the drop locker.';
    if (v.into === 'custodian' && blank(v.custodian)) e.custodian = 'Choose the custodian.';
    if (settings.evidenceTagsPrePrinted && blank(v.tag)) e.tag = 'Enter or scan the number printed on the bag.';
    const time = checkActTime(v.when ?? '', occurrence, v.reason ?? '', zone, settings);
    if (time && !e[time.field]) e[time.field] = time.message;
    return e;
  };

  // The server's property names and its rule codes, on the form's fields.
  const fieldFor = (key: string): string | undefined =>
    ({
      custodyreason: 'custodyReason',
      categorycode: 'category',
      quantity: 'quantity',
      packagingcode: 'packaging',
      sealnumber: 'seal',
      currencyamount: 'amount',
      grossweight: 'weight',
      weightunit: 'unit',
      dropofflocationid: 'locker',
      custodianuserid: 'custodian',
      witnessuserid: 'witness',
      seizurebasis: 'seizureBasis',
      isfrompawnshop: 'pawnshop',
      preprintedtag: 'tag',
      occurredat: 'when',
      occurredatutc: 'when',
      reason: 'reason',
      notes: 'notes',
    })[key];

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setProblem(undefined);
    setOther([]);
    const found = check();
    setErrors(found);
    setSubmitCount((n) => n + 1);
    if (Object.keys(found).length > 0) return;
    setBusy(true);
    try {
      const taken = await takeIntoEvidence({
        ownerType,
        ownerId,
        entryId: entry.involvementId,
        custodyReason: v.reasonCode as CustodyReason,
        categoryCode: v.category ?? null,
        values: valuesBody(v),
        dropOffLocationId: v.into === 'locker' ? v.locker : null,
        custodianUserId: v.into === 'custodian' ? v.custodian : null,
        witnessUserId: text(v.witness),
        seizureBasis: blank(v.seizureBasis) ? null : (v.seizureBasis as SeizureBasis),
        isFromPawnshop: v.pawnshop === 'yes' ? true : v.pawnshop === 'no' ? false : null,
        prePrintedTag: settings.evidenceTagsPrePrinted ? text(v.tag) : null,
        occurredAt: occurredAtIso(v.when ?? '', occurrence, zone, settings) ?? null,
        reason: text(v.reason),
        notes: text(v.notes),
      });
      await queryClient.invalidateQueries({ queryKey: evidenceKeys.all });
      setV({});
      await onTaken(taken);
    } catch (e) {
      const placed = placeServerErrors(e, fieldFor, {
        'evidence.reason': 'custodyReason',
        'evidence.category': 'category',
        'evidence.values': 'quantity',
        'evidence.packaging': 'packaging',
        'evidence.seal': 'seal',
        'evidence.amount': 'amount',
        'evidence.weight': 'weight',
        'evidence.weight-unit': 'unit',
        'evidence.submit.to': 'into',
        'evidence.submit.storage': 'locker',
        'evidence.location.inactive': 'locker',
        'evidence.person': 'custodian',
        'evidence.person.cannot-act': 'custodian',
        'evidence.submit.self': 'custodian',
        'evidence.witness.required': 'witness',
        'evidence.witness.self': 'witness',
        'evidence.seizure-basis': 'seizureBasis',
        'evidence.pawnshop': 'pawnshop',
        'evidence.tag': 'tag',
        'evidence.tag.required': 'tag',
        'evidence.tag-used': 'tag',
        'evidence.reason-required': 'reason',
      });
      if (placed) {
        setErrors(placed.errors);
        setOther(placed.other);
      } else setProblem(e);
    } finally {
      setBusy(false);
    }
  };

  const labels: Record<string, string> = {
    custodyReason: 'Held as',
    category: 'Category',
    quantity: 'Pieces',
    packaging: 'Packaging',
    seal: 'Seal number',
    amount: 'Amount counted',
    weight: 'Gross weight',
    unit: 'Weight unit',
    into: 'Submit it into',
    locker: 'Drop locker',
    custodian: 'Custodian',
    witness: 'Witness',
    seizureBasis: 'Seized under',
    pawnshop: 'From a pawnshop',
    tag: 'Tag number',
    when: 'When it was submitted',
    whenChoice: 'Which time',
    reason: 'Reason',
    notes: 'Notes',
  };
  const id = (name: string) => fieldId(formId, name);
  const title = `Take item ${entry.itemNumber} into evidence`;

  return (
    <section className={styles.subform} aria-labelledby={`${formId}-title`}>
      <h4 id={`${formId}-title`} ref={heading} tabIndex={-1} className={styles.subformTitle}>
        {title}
      </h4>
      <p className={styles.muted}>{entry.title}</p>
      <Form id={formId} label={title} onSubmit={(e) => void submit(e)} className={styles.actForm}>
        <ErrorSummary
          formId={formId}
          errors={asFieldErrors(errors)}
          labels={labels}
          other={other}
          submitCount={submitCount}
        />
        {problem !== undefined && (
          <ProblemMessage error={problem} action="It was not taken in" onDismiss={() => setProblem(undefined)} />
        )}
        <SelectField
          id={id('custodyReason')}
          label="Held as"
          isRequired
          options={reasons.map((r) => ({ id: r, label: reasonLabels[r] }))}
          selectedKey={v.reasonCode}
          onSelectionChange={(key) => {
            set('reasonCode', key);
            setErrors((prev) => without(prev, 'custodyReason'));
          }}
          placeholder="Choose why the agency holds it"
          error={errors.custodyReason}
        />
        <SelectField
          id={id('category')}
          label="Category"
          isRequired
          help="Decides how long it is kept and who must witness it."
          options={pick(categories.data)}
          selectedKey={v.category}
          onSelectionChange={(key) => set('category', key)}
          placeholder={categories.isLoading ? 'Loading the categories…' : 'Choose the category'}
          error={errors.category}
        />
        <ValuesFields id={id} v={v} set={set} errors={errors} packaging={pick(packaging.data)} canReadPicklists />
        <SelectField
          id={id('into')}
          label="Submit it into"
          isRequired
          help="A custodian accepts it into storage from there."
          options={[
            { id: 'locker', label: 'A drop locker' },
            { id: 'custodian', label: 'The hands of a custodian' },
          ]}
          selectedKey={v.into as SubmitInto | undefined}
          onSelectionChange={(key) => set('into', key)}
          placeholder="Choose where it goes"
          error={errors.into}
        />
        {v.into === 'locker' && (
          <SelectField
            id={id('locker')}
            label="Drop locker"
            isRequired
            options={lockers}
            selectedKey={v.locker}
            onSelectionChange={(key) => set('locker', key)}
            placeholder={locations.isLoading ? 'Loading the lockers…' : 'Choose the drop locker'}
            error={errors.locker}
          />
        )}
        {v.into === 'custodian' && (
          <SelectField
            id={id('custodian')}
            label="Custodian"
            isRequired
            help="They record accepting it in their own session."
            options={custodians}
            selectedKey={v.custodian}
            onSelectionChange={(key) => set('custodian', key)}
            placeholder={people.isLoading ? 'Loading…' : 'Choose the custodian'}
            error={errors.custodian}
          />
        )}
        <SelectField
          id={id('witness')}
          label="Witness"
          help="A second person present, who confirms it in their own session. Your agency has some classes witnessed (by default drugs and currency)."
          options={[{ id: '', label: 'No witness' }, ...witnesses]}
          selectedKey={v.witness ?? ''}
          onSelectionChange={(key) => set('witness', key)}
          error={errors.witness}
        />
        {bases.length > 0 && (
          <SelectField
            id={id('seizureBasis')}
            label="Seized under"
            help="For a firearm or other weapon: the lawful basis it was seized under."
            options={[
              { id: '', label: 'Not a firearm or other weapon' },
              ...bases.map((b) => ({ id: b, label: seizureBasisLabels[b] ?? b })),
            ]}
            selectedKey={v.seizureBasis ?? ''}
            onSelectionChange={(key) => set('seizureBasis', key)}
            error={errors.seizureBasis}
          />
        )}
        {settings.evidenceRecordsPawnshop && (
          <SelectField
            id={id('pawnshop')}
            label="From a pawnshop"
            help="For an item your agency has recorded as stolen or recovered: whether it came from a pawnshop."
            options={[
              { id: '', label: 'Not recorded as stolen or recovered' },
              { id: 'yes', label: 'Yes, from a pawnshop' },
              { id: 'no', label: 'No' },
            ]}
            selectedKey={v.pawnshop ?? ''}
            onSelectionChange={(key) => set('pawnshop', key)}
            error={errors.pawnshop}
          />
        )}
        {settings.evidenceTagsPrePrinted && (
          <TagField
            id={id('tag')}
            label="Tag number"
            help="The number printed on the bag: type it or scan it."
            isRequired
            value={v.tag ?? ''}
            onChange={(x) => set('tag', x)}
            error={errors.tag}
          />
        )}
        <DateTimeField
          id={id('when')}
          label="When it was submitted"
          description={`Leave blank for now. In ${zone}.`}
          value={v.when ?? ''}
          onChange={(x) => {
            set('when', x);
            setOccurrence('');
          }}
          timeZone={zone}
          error={errors.when}
        />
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
        <TextField
          id={id('reason')}
          label="Reason"
          description="Needed when it is recorded more than 15 minutes after it happened."
          multiline
          rows={2}
          value={v.reason ?? ''}
          onChange={(x) => set('reason', x)}
          maxLength={500}
          error={errors.reason}
        />
        <TextField
          id={id('notes')}
          label="Notes"
          help="For the custodians: where it was found, how it is packed."
          multiline
          rows={3}
          value={v.notes ?? ''}
          onChange={(x) => set('notes', x)}
          maxLength={2000}
          error={errors.notes}
        />
        <div className={styles.formActions}>
          <Button type="submit" variant="primary" isDisabled={busy} isPending={busy}>
            Take into evidence
          </Button>
          <Button variant="quiet" onPress={onCancel} isDisabled={busy}>
            Cancel
          </Button>
        </div>
      </Form>
    </section>
  );
}
