// The steps on a disposition request (roadmap 1.11, D14 to D18; PR 10b), as the case page has its own: a toolbar of what the user may do
// now (offeredSteps.ts), and one form at a time in place. Each is a command the server checks again in full; its refusal is shown
// in its own words, naming each tag, with the form kept. Every step names the version of the terms on the screen, so nobody signs or
// approves what was changed since they read it.
import { useId, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import type { AgencySettings } from '../../api/agency';
import { isProblem } from '../../api/problems';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Permissions } from '../../auth/permissions';
import { Button } from '../../components/Button';
import { DateTimeField } from '../../components/DateTimeField';
import { fieldId } from '../../components/form';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { checkActTime, needsOccurrence, occurredAtIso, todayIn, type Occurrence } from './actTime';
import { evidenceKeys, peopleQuery } from './api';
import {
  cancelDisposition,
  carryOutDisposition,
  changeDisposition,
  decideDisposition,
  dispositionKeys,
  maxCarriedOut,
  recipientQuery,
  removeFromDisposition,
  seenItems,
  signOffDisposition,
  termsChangedCode,
  type Disposition,
  type DispositionItem,
} from './dispositionApi';
import { offeredSteps, type OfferedStep, type Step } from './offeredSteps';
import {
  checkTerms,
  goesToAParty,
  termsBody,
  termsCodeFields,
  termsFieldFor,
  termsLabels,
  valuesOfTerms,
} from './dispositionTerms';
import { DispositionTermsFields, fieldsShown } from './DispositionTermsFields';
import { nameLabel } from '../arrests/ArresteePicker';
import { formatDate } from './display';
import type { Errors } from './formErrors';
import {
  attestationLabels,
  identificationLabels,
  type Attestation,
  type DispositionKind,
  type Identification,
} from './labels';
import { StepForm } from './StepForm';
import { TagList, textLeftIn } from './TagList';
import { useFormSend } from './useFormSend';
import { useFormValues } from './useFormValues';
import styles from './evidence.module.css';

/** The button that carries a request of each kind out, and what is said once it is done. */
const carryOutWords: Record<DispositionKind, { button: string; done: string }> = {
  ReturnToOwner: { button: 'Give it back', done: 'given back' },
  Destroy: { button: 'Record the destruction', done: 'recorded as destroyed' },
  Sale: { button: 'Record the sale', done: 'recorded as sold' },
  DeliverForDisposition: { button: 'Record the delivery', done: 'delivered' },
  ConvertToAgencyUse: { button: 'Record the conversion', done: 'converted to agency use' },
  TransferPermanently: { button: 'Record the transfer', done: 'transferred' },
  KeptByParty: { button: 'Record that the party kept it', done: 'recorded as kept by the party' },
  WriteOff: { button: 'Write it off', done: 'written off' },
  Retain: { button: 'Keep it until its day', done: 'kept until the day given' },
};

const stepLabel = (step: Step, kind: DispositionKind): string =>
  ({
    signOffAsCaseOfficer: 'Sign off as case officer',
    recordProsecutor: 'Record the prosecutor’s sign-off',
    approve: 'Approve',
    deny: 'Deny',
    carryOut: carryOutWords[kind].button,
    change: 'Change the request',
    remove: 'Take items off',
    cancel: 'Cancel the request',
  })[step];

const items = (n: number) => `${n.toLocaleString('en-US')} ${n === 1 ? 'item' : 'items'}`;

interface StepProps {
  request: Disposition;
  offered: OfferedStep;
  settings: AgencySettings;
  title: string;
  /** Reads the request again and closes the step: the form stays busy until then. */
  onDone: (text: string) => Promise<void>;
  onCancel: () => void;
}

export function DispositionSteps({
  request,
  settings,
  onDone,
}: {
  request: Disposition;
  settings: AgencySettings;
  /** What to say once a step is taken; the request is read again before. */
  onDone: (text: string) => void;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  /** The step open, and the version of the terms it was opened on. */
  const [open, setOpen] = useState<{ step: Step; version: number }>();
  const [finishing, setFinishing] = useState(false);
  const toolbar = useRef<HTMLDivElement>(null);
  const steps = offeredSteps(request, user);
  // The request changed under an open form (the page reads it again when the window is returned to): what was typed was about other
  // terms, or the step is not the user's any more, so it closes and says so.
  const offered = open?.version === request.termsVersion ? steps.find((s) => s.step === open.step) : undefined;
  const overtaken = open !== undefined && !offered && !finishing;
  const done = async (text: string) => {
    setFinishing(true);
    await queryClient.invalidateQueries({ queryKey: evidenceKeys.all });
    setOpen(undefined);
    setFinishing(false);
    onDone(text);
  };
  const close = () => {
    const step = open?.step;
    setOpen(undefined);
    requestAnimationFrame(() => toolbar.current?.querySelector<HTMLElement>(`[data-step="${step}"]`)?.focus());
  };
  if (steps.length === 0 && !overtaken) return null;
  return (
    <section className={styles.card} aria-labelledby="disposition-steps-title">
      <h2 id="disposition-steps-title" className={styles.cardTitle}>
        What you can do
      </h2>
      {offered ? (
        <StepBody
          key={`${offered.step}|${request.termsVersion}`}
          request={request}
          offered={offered}
          settings={settings}
          title={stepLabel(offered.step, request.kind)}
          onDone={done}
          onCancel={close}
        />
      ) : (
        <>
          {overtaken && (
            <StatusMessage kind="warning" dismissible onDismiss={() => setOpen(undefined)}>
              The request changed while “{stepLabel(open.step, request.kind)}” was open, so it closed. Look below
              whether it was recorded before you do it again.
            </StatusMessage>
          )}
          <div ref={toolbar} className={styles.actions}>
            {steps.map(({ step }) => (
              <Button
                key={step}
                data-step={step}
                variant={['approve', 'carryOut', 'signOffAsCaseOfficer'].includes(step) ? 'primary' : 'secondary'}
                onPress={() => setOpen({ step, version: request.termsVersion })}
              >
                {stepLabel(step, request.kind)}
              </Button>
            ))}
          </div>
        </>
      )}
    </section>
  );
}

/** `useFormSend` for a step: terms changed since they were read (409) are read again, and the form closes on them. */
function useStepSend(...args: Parameters<typeof useFormSend>) {
  const queryClient = useQueryClient();
  const form = useFormSend(...args);
  return {
    ...form,
    send: (found: Errors, act: () => Promise<unknown>, after?: () => Promise<unknown>) =>
      form.send(
        found,
        () =>
          act().catch((e: unknown) => {
            if (isProblem(e, termsChangedCode)) void queryClient.invalidateQueries({ queryKey: dispositionKeys.all });
            throw e;
          }),
        after,
      ),
  };
}

/** Which of the items the step is for. One is chosen by itself; of several, those `ready` start chosen. */
function useChosen(all: DispositionItem[], ready: (i: DispositionItem) => boolean, limit = Number.POSITIVE_INFINITY) {
  const [chosen, setChosen] = useState<ReadonlySet<string>>(
    () => new Set((all.length === 1 ? all : all.filter(ready).slice(0, limit)).map((i) => i.itemId)),
  );
  // An item that has left the step since the form opened (someone else acted on it) is not sent.
  const named = all.filter((i) => chosen.has(i.itemId));
  return { named, ids: named.map((i) => i.itemId), chosen, setChosen };
}

function ItemChoice({
  all,
  choice,
  error,
  id,
  clear,
}: {
  all: DispositionItem[];
  choice: ReturnType<typeof useChosen>;
  error: string | undefined;
  id: string;
  clear: () => void;
}) {
  // The only one left once others left the step may be one the user did not choose: it is then still a choice.
  if (all.length === 1 && choice.named.length === 1)
    return (
      <p>
        For tag <span className={styles.mono}>{all[0]?.tagNumber}</span>.
      </p>
    );
  const change = (next: ReadonlySet<string>) => {
    choice.setChosen(next);
    clear();
  };
  const every = choice.named.length === all.length;
  return (
    <fieldset id={id} tabIndex={-1} className={styles.fieldset} aria-describedby={error ? `${id}-error` : undefined}>
      <legend>
        Items ({choice.named.length.toLocaleString()} of {all.length.toLocaleString()})
      </legend>
      {error && (
        <p id={`${id}-error`} className={styles.refusal}>
          {error}
        </p>
      )}
      <div className={styles.itemChoice}>
        {all.map((i) => (
          <CheckboxField
            key={i.itemId}
            label={i.tagNumber}
            isSelected={choice.chosen.has(i.itemId)}
            onChange={(on) => {
              const next = new Set(choice.chosen);
              if (on) next.add(i.itemId);
              else next.delete(i.itemId);
              change(next);
            }}
          />
        ))}
      </div>
      <div className={styles.actions}>
        <Button variant="quiet" onPress={() => change(every ? new Set() : new Set(all.map((i) => i.itemId)))}>
          {every ? 'Choose none' : 'Choose all'}
        </Button>
      </div>
    </fieldset>
  );
}

const chooseItems = 'Choose at least one item.';

/** The record a return points at was merged into another since the request was set: both names, to compare before letting it go. */
export function MergedRecipient({ request }: { request: Disposition }) {
  const user = useCurrentUser();
  const id = request.terms.recipientMergedSince ? request.terms.recipientNameId : null;
  const { data } = useQuery({
    ...recipientQuery(id ?? ''),
    enabled: Boolean(id) && hasPermission(user, Permissions.recordsRead),
  });
  if (!id) return null;
  return (
    <p className={styles.refusal}>
      The request names {request.terms.recipientName}. That name record was merged into another since
      {data ? `: ${nameLabel(data)} (#${data.recordNumber})` : ''}. Compare the two, and the identification shown,
      before anything goes.
    </p>
  );
}

function SignOffStep({ request, offered, title, onDone, onCancel }: StepProps) {
  const formId = `step-${useId().replace(/:/g, '')}`;
  const form = useStepSend((key) => ({ itemids: 'items' })[key]);
  const choice = useChosen(offered.items, () => true);
  const standsIn = choice.named.some((i) => !i.isCaseOfficer);
  const submit = async () => {
    await form.send(
      choice.ids.length ? {} : { items: chooseItems },
      () =>
        signOffDisposition(request.id, {
          kind: 'CaseOfficer',
          termsVersion: request.termsVersion,
          itemIds: choice.ids,
          prosecutorName: null,
          prosecutorOffice: null,
          signedOn: null,
          documentReference: null,
          attestsGround: null,
        }),
      () => onDone(`You signed off ${items(choice.ids.length)}.`),
    );
  };
  return (
    <StepForm
      formId={formId}
      title={title}
      intro={
        standsIn
          ? 'The case officer has left the agency, so you sign in their place, and the record says so. Whoever signs does not approve it.'
          : 'You say that the case no longer needs these items. Whoever signs does not approve it.'
      }
      form={form}
      labels={{ items: 'Items' }}
      submitLabel="Sign off"
      failure="Nothing was signed off"
      onSubmit={() => void submit()}
      onCancel={onCancel}
    >
      <ItemChoice
        all={offered.items}
        choice={choice}
        error={form.errors.items}
        id={fieldId(formId, 'items')}
        clear={() => form.clear('items')}
      />
    </StepForm>
  );
}

function ProsecutorStep({ request, offered, settings, title, onDone, onCancel }: StepProps) {
  const formId = `step-${useId().replace(/:/g, '')}`;
  const form = useStepSend(
    (key) =>
      ({
        itemids: 'items',
        prosecutorname: 'name',
        name: 'name',
        prosecutoroffice: 'office',
        office: 'office',
        signedon: 'signedOn',
        documentreference: 'document',
        attestsground: 'attests',
      })[key],
  );
  const values = useFormValues({}, form.clear);
  const choice = useChosen(offered.items, () => true);
  useReportUnsaved(values.changed);
  // What the document must say, each once: the server's own words.
  const asked = [...new Set(choice.named.flatMap((i) => (i.prosecutorMustAttest ? [i.prosecutorMustAttest] : [])))];
  // A tick is for the words it stood beside: another choice of items that changes them takes it back.
  const attests = values.v('attests') !== '' && values.v('attests') === asked.join();
  const today = todayIn(settings.timeZoneId);
  const id = (name: string) => fieldId(formId, name);
  const submit = async () => {
    const found: Errors = {};
    if (!choice.ids.length) found.items = chooseItems;
    if (!values.text('name')) found.name = 'Name the prosecutor who signed.';
    if (!values.text('office')) found.office = 'Give their office.';
    if (!values.v('signedOn')) found.signedOn = 'Give the day they signed.';
    else if (values.v('signedOn') > today) found.signedOn = 'It cannot be signed in the future.';
    if (!values.text('document')) found.document = 'Say which document: its number, or how it was sent and when.';
    await form.send(
      found,
      () =>
        signOffDisposition(request.id, {
          kind: 'Prosecutor',
          termsVersion: request.termsVersion,
          itemIds: choice.ids,
          prosecutorName: values.text('name'),
          prosecutorOffice: values.text('office'),
          signedOn: values.v('signedOn'),
          documentReference: values.text('document'),
          attestsGround: asked.length > 0 ? attests : null,
        }),
      () => onDone(`The prosecutor’s sign-off is recorded for ${items(choice.ids.length)}.`),
    );
  };
  const field = (name: string, label: string, maxLength: number) => (
    <TextField
      id={id(name)}
      label={label}
      isRequired
      value={values.v(name)}
      onChange={values.set(name)}
      maxLength={maxLength}
      error={form.errors[name]}
    />
  );
  return (
    <StepForm
      formId={formId}
      title={title}
      intro="From the document the prosecutor sent. Whoever records it neither approves the request nor carries it out."
      form={form}
      labels={{
        items: 'Items',
        name: 'Prosecutor',
        office: 'Office',
        signedOn: 'Day signed',
        document: 'Document',
        attests: 'What the document says',
      }}
      submitLabel="Record the sign-off"
      failure="The sign-off was not recorded"
      onSubmit={() => void submit()}
      onCancel={onCancel}
    >
      <ItemChoice
        all={offered.items}
        choice={choice}
        error={form.errors.items}
        id={id('items')}
        clear={() => form.clear('items')}
      />
      {field('name', 'Prosecutor', 150)}
      {field('office', 'Office', 150)}
      <TextField
        id={id('signedOn')}
        label="Day signed"
        type="date"
        isRequired
        value={values.v('signedOn')}
        onChange={values.set('signedOn')}
        error={form.errors.signedOn}
      />
      {field('document', 'Document', 100)}
      {asked.length > 0 && (
        <CheckboxField
          id={id('attests')}
          label="The document says what the law asks of it"
          description={`It must say that: ${asked.join('; ')}.`}
          isSelected={attests}
          onChange={(on) => values.set('attests')(on ? asked.join() : '')}
          error={form.errors.attests}
        />
      )}
    </StepForm>
  );
}

function DecideStep({ request, offered, title, onDone, onCancel }: StepProps) {
  const approve = offered.step === 'approve';
  const formId = `step-${useId().replace(/:/g, '')}`;
  const form = useStepSend((key) => ({ itemids: 'items', note: 'note' })[key], {
    'evidence.disposition.note': 'note',
  });
  const values = useFormValues({}, form.clear);
  // Of several, an approval starts with those nothing stands in the way of; a denial names none by itself.
  const choice = useChosen(offered.items, (i) => approve && i.signOffsNeeded.length === 0 && i.blockers.length === 0);
  useReportUnsaved(values.changed);
  const submit = async () => {
    const found: Errors = {};
    if (!choice.ids.length) found.items = chooseItems;
    const note = values.text('note');
    if (!approve && (note ?? '').length < 5) found.note = 'Say why it is denied, in at least 5 characters.';
    await form.send(
      found,
      () => decideDisposition(request.id, request.termsVersion, approve, choice.ids, note),
      () =>
        onDone(
          approve
            ? `Approved for ${items(choice.ids.length)}. Someone else carries it out.`
            : `Denied for ${items(choice.ids.length)}.`,
        ),
    );
  };
  return (
    <StepForm
      formId={formId}
      title={title}
      intro={
        approve
          ? 'You let the items go as asked. You will neither carry it out nor witness it.'
          : 'A denied item leaves the request, with your reason on file.'
      }
      form={form}
      labels={{ items: 'Items', note: 'Note' }}
      submitLabel={approve ? 'Approve it' : 'Deny it'}
      failure="Nothing was decided"
      danger={!approve}
      onSubmit={() => void submit()}
      onCancel={onCancel}
    >
      {approve && <MergedRecipient request={request} />}
      <ItemChoice
        all={offered.items}
        choice={choice}
        error={form.errors.items}
        id={fieldId(formId, 'items')}
        clear={() => form.clear('items')}
      />
      <TextField
        id={fieldId(formId, 'note')}
        label="Note"
        isRequired={!approve}
        multiline
        rows={3}
        value={values.v('note')}
        onChange={values.set('note')}
        maxLength={500}
        error={form.errors.note}
      />
    </StepForm>
  );
}

function CarryOutStep({ request, offered, settings, title, onDone, onCancel }: StepProps) {
  const { kind } = request;
  const formId = `step-${useId().replace(/:/g, '')}`;
  const form = useStepSend(
    (key) =>
      ({
        itemids: 'items',
        witnessuserid: 'witness',
        identification: 'identification',
        receipt: 'taker',
        personname: 'taker',
        personnumber: 'takerNumber',
        reference: 'reference',
        attestations: 'attests',
        occurredat: 'when',
        occurredatutc: 'when',
        reason: 'reason',
      })[key],
    { 'evidence.person.self': 'witness', 'evidence.person.cannot-act': 'witness' },
  );
  const values = useFormValues({}, form.clear);
  const [occurrence, setOccurrence] = useState<Occurrence>('');
  // Each thing confirmed, with the items it was confirmed of.
  const [attested, setAttested] = useState<Partial<Record<Attestation, string[]>>>({});
  const today = todayIn(settings.timeZoneId);
  const inTime = (i: DispositionItem) => !i.mayGoOn || i.mayGoOn <= today;
  // Already with the party the request names: nobody hands it over now.
  const isThere = (i: DispositionItem) => goesToAParty(kind) && i.status === 'CheckedOut';
  // One receipt is sent for all, so those already with the party are recorded apart from those handed over now.
  const someHere = offered.items.some((i) => inTime(i) && !isThere(i));
  const choice = useChosen(offered.items, (i) => inTime(i) && !(someHere && isThere(i)), maxCarriedOut);
  const destroys = kind === 'Destroy';
  const people = useQuery({ ...peopleQuery, enabled: destroys });
  useReportUnsaved(values.changed || Object.values(attested).some((of) => of.length > 0));

  // One box for each thing asked of any item chosen; what none of them asks for is a 400, so it is not sent.
  const asked = [...new Set(choice.named.flatMap((i) => i.attestationsNeeded))];
  const askedOf = (a: Attestation) => choice.named.filter((i) => i.attestationsNeeded.includes(a)).map((i) => i.itemId);
  // A tick is for the items it stood beside: one chosen since asks for it again.
  const isAttested = (a: Attestation) => askedOf(a).every((item) => attested[a]?.includes(item));
  const isReturn = kind === 'ReturnToOwner';
  const toAParty = goesToAParty(kind);
  const stillHere = !toAParty || choice.named.some((i) => !isThere(i));
  const zone = settings.timeZoneId;
  const id = (name: string) => fieldId(formId, name);
  const submit = async () => {
    const found: Errors = {};
    if (!choice.ids.length) found.items = chooseItems;
    else if (choice.ids.length > maxCarriedOut) found.items = `Choose at most ${maxCarriedOut} items at a time.`;
    else if (stillHere && choice.named.some(isThere))
      found.items = `The party already has ${choice.named
        .filter(isThere)
        .map((i) => i.tagNumber)
        .join(', ')}. Record what it already has apart from what is handed over now.`;
    if (destroys && request.needsDestructionWitness && !values.v('witness'))
      found.witness = 'Name the second person who watched it.';
    if (toAParty && stillHere && !values.text('taker')) found.taker = 'Name who took it for them.';
    if (isReturn && !values.v('identification')) found.identification = 'Say what identification they showed.';
    if (asked.some((a) => !isAttested(a))) found.attests = 'Confirm each of these, or do not carry it out yet.';
    const time = checkActTime(values.v('when'), occurrence, values.v('reason'), zone, settings);
    if (time) found[time.field] = time.message;
    const taker = values.text('taker');
    const receipt =
      toAParty && stillHere
        ? {
            personName: taker,
            personNumber: values.text('takerNumber'),
            reference: kind === 'KeptByParty' ? null : values.text('reference'),
          }
        : isReturn && taker
          ? { personName: taker, personNumber: null, reference: null }
          : null;
    await form.send(
      found,
      () =>
        carryOutDisposition(request.id, {
          termsVersion: request.termsVersion,
          itemIds: choice.ids,
          witnessUserId: destroys ? values.v('witness') || null : null,
          receipt,
          identification: isReturn ? (values.v('identification') as Identification) : null,
          attestations: asked.length > 0 ? asked : null,
          occurredAt: occurredAtIso(values.v('when'), occurrence, zone, settings) ?? null,
          reason: values.text('reason'),
        }),
      () =>
        onDone(
          `${items(choice.ids.length)} ${carryOutWords[kind].done}.${destroys && values.v('witness') ? ' It counts once the witness confirms it in their own session.' : ''}`,
        ),
    );
  };
  const text = (
    name: string,
    label: string,
    maxLength: number,
    more: Partial<React.ComponentProps<typeof TextField>> = {},
  ) => (
    <TextField
      id={id(name)}
      label={label}
      value={values.v(name)}
      onChange={values.set(name)}
      maxLength={maxLength}
      error={form.errors[name]}
      {...more}
    />
  );
  const later = choice.named.filter((i) => !inTime(i));
  return (
    <StepForm
      formId={formId}
      title={title}
      intro={
        kind === 'Retain'
          ? 'The items stay where they are.'
          : 'Record it once it is done. The custody of the items ends with it.'
      }
      form={form}
      labels={{
        items: 'Items',
        witness: 'Witness',
        taker: 'Who took it',
        takerNumber: 'Their staff or badge number',
        reference: 'Their reference',
        identification: 'Identification shown',
        attests: 'To confirm',
        when: 'When it happened',
        whenChoice: 'Which time',
        reason: 'Reason',
      }}
      submitLabel={title}
      failure="Nothing was carried out"
      danger={kind !== 'Retain'}
      onSubmit={() => void submit()}
      onCancel={onCancel}
    >
      <MergedRecipient request={request} />
      <ItemChoice
        all={offered.items}
        choice={choice}
        error={form.errors.items}
        id={id('items')}
        clear={() => form.clear('items')}
      />
      {later.map((i) => (
        <p key={i.itemId} className={styles.refusal}>
          Tag {i.tagNumber} may go on {formatDate(i.mayGoOn ?? '')} at the earliest.
        </p>
      ))}
      {destroys && (
        <SelectField
          id={id('witness')}
          label="Witness"
          isRequired={request.needsDestructionWitness === true}
          help="The second person who watched it. They confirm it in their own session, and only then is the item destroyed on the record. Whoever approved it is not the witness."
          options={[
            ...(request.needsDestructionWitness ? [] : [{ id: '', label: 'No witness' }]),
            ...(people.data ?? []).map((p) => ({ id: p.userId, label: p.name })),
          ]}
          selectedKey={values.v('witness') || (request.needsDestructionWitness ? null : '')}
          onSelectionChange={values.set('witness')}
          placeholder={people.isLoading ? 'Loading the people…' : 'Choose the witness'}
          error={form.errors.witness}
        />
      )}
      {people.error && <ProblemMessage error={people.error} action="Could not load the people to choose from" />}
      {toAParty && stillHere && (
        <>
          {text('taker', 'Who took it for them', 150, { isRequired: true, autoCapitalize: 'words' })}
          {text('takerNumber', 'Their staff or badge number', 30, {
            help: 'Never the number of an identity document.',
            spellCheck: false,
          })}
          {kind !== 'KeptByParty' && text('reference', 'Their reference', 50, { spellCheck: false })}
        </>
      )}
      {isReturn && (
        <>
          <SelectField
            id={id('identification')}
            label="Identification shown"
            isRequired
            description="The kind only: its number is never recorded."
            options={(Object.keys(identificationLabels) as Identification[]).map((x) => ({
              id: x,
              label: identificationLabels[x],
            }))}
            selectedKey={values.v('identification') || null}
            onSelectionChange={values.set('identification')}
            placeholder="Choose what they showed"
            error={form.errors.identification}
          />
          {text('taker', 'Who took it', 150, {
            autoCapitalize: 'words',
            description: `Leave blank if ${request.terms.recipientName ?? 'the recipient'} took it in person. For an organization, always name the person.`,
          })}
        </>
      )}
      {asked.length > 0 && (
        <fieldset id={id('attests')} tabIndex={-1} className={styles.fieldset}>
          <legend>Confirm</legend>
          {form.errors.attests && <p className={styles.refusal}>{form.errors.attests}</p>}
          {asked.map((a) => (
            <CheckboxField
              key={a}
              label={attestationLabels[a]}
              isSelected={isAttested(a)}
              onChange={(on) => {
                setAttested({ ...attested, [a]: on ? askedOf(a) : [] });
                form.clear('attests');
              }}
            />
          ))}
        </fieldset>
      )}
      <DateTimeField
        id={id('when')}
        label="When it happened"
        description={`Leave blank for now. In ${zone}.`}
        value={values.v('when')}
        onChange={(x) => {
          values.set('when')(x);
          setOccurrence('');
        }}
        timeZone={zone}
        error={form.errors.when}
      />
      {needsOccurrence(values.v('when'), zone, settings) && (
        <SelectField
          key={values.v('when')}
          id={id('whenChoice')}
          label="Which time"
          isRequired
          options={[
            { id: 'earlier', label: 'The first time (daylight saving time)' },
            { id: 'later', label: 'The second time (standard time)' },
          ]}
          selectedKey={occurrence || null}
          onSelectionChange={(key) => {
            setOccurrence(key as Occurrence);
            form.clear('whenChoice');
          }}
          error={form.errors.whenChoice}
        />
      )}
      {text('reason', 'Reason', 500, {
        multiline: true,
        rows: 2,
        help: 'Needed when it is recorded more than 15 minutes after it happened.',
      })}
    </StepForm>
  );
}

function ChangeStep({ request, settings, title, onDone, onCancel }: StepProps) {
  const user = useCurrentUser();
  const formId = `step-${useId().replace(/:/g, '')}`;
  const form = useStepSend(termsFieldFor, termsCodeFields);
  const values = useFormValues(
    { ...valuesOfTerms(request.terms), recipientLabel: request.terms.recipientName ?? '' },
    form.clear,
  );
  const [tags, setTags] = useState<string[]>([]);
  useReportUnsaved(values.changed || tags.length > 0);
  // Items are added only while nobody has signed off or decided anything on it, ever.
  const mayAdd = seenItems(request).every((i) => i.signOffs.length === 0 && i.decisions.length === 0);
  const id = (name: string) => fieldId(formId, name);
  const submit = async () => {
    const fields = fieldsShown(request.kind, values, settings, user);
    const found = checkTerms(request.kind, fields, values.v, todayIn(settings.timeZoneId));
    if (!values.changed && tags.length === 0 && Object.keys(found).length === 0)
      found.reason = 'Nothing is changed yet.';
    const left = mayAdd && textLeftIn(id('tags'));
    if (left) found.tags = left;
    // The server says whether what is asked for changed: a space more, for one, is no change.
    let version = request.termsVersion;
    await form.send(
      found,
      async () => {
        ({ termsVersion: version } = await changeDisposition(
          request.id,
          request.termsVersion,
          termsBody(fields, values.v),
          tags,
        ));
      },
      () =>
        onDone(
          version !== request.termsVersion
            ? 'The request is changed. It is signed off and approved again.'
            : tags.length > 0
              ? 'The items are added.'
              : 'Nothing was changed: the request asks for the same as before.',
        ),
    );
  };
  return (
    <StepForm
      formId={formId}
      title={title}
      intro="A change of what is asked for sets every sign-off and approval aside: they are given again."
      form={form}
      labels={termsLabels}
      submitLabel="Save the change"
      failure="The request was not changed"
      onSubmit={() => void submit()}
      onCancel={onCancel}
    >
      <DispositionTermsFields kind={request.kind} form={values} errors={form.errors} settings={settings} id={id} />
      {mayAdd && (
        <TagList
          label="Add items"
          tags={tags}
          onChange={(next) => {
            setTags(next);
            form.clear('tags');
          }}
          error={form.errors.tags}
          id={id('tags')}
        />
      )}
    </StepForm>
  );
}

function RemoveStep({ request, offered, title, onDone, onCancel }: StepProps) {
  const formId = `step-${useId().replace(/:/g, '')}`;
  const form = useStepSend((key) => ({ itemids: 'items' })[key]);
  const choice = useChosen(offered.items, () => false);
  const submit = async () => {
    await form.send(
      choice.ids.length ? {} : { items: chooseItems },
      () => removeFromDisposition(request.id, choice.ids),
      () => onDone(`${items(choice.ids.length)} taken off the request.`),
    );
  };
  return (
    <StepForm
      formId={formId}
      title={title}
      intro="Nothing happens to the items themselves, and they can be asked for again."
      form={form}
      labels={{ items: 'Items' }}
      submitLabel="Take them off"
      failure="Nothing was taken off"
      onSubmit={() => void submit()}
      onCancel={onCancel}
    >
      <ItemChoice
        all={offered.items}
        choice={choice}
        error={form.errors.items}
        id={fieldId(formId, 'items')}
        clear={() => form.clear('items')}
      />
    </StepForm>
  );
}

function CancelStep({ request, title, onDone, onCancel }: StepProps) {
  const formId = `step-${useId().replace(/:/g, '')}`;
  const form = useStepSend((key) => ({ reason: 'reason' })[key], { 'evidence.disposition.note': 'reason' });
  const values = useFormValues({}, form.clear);
  useReportUnsaved(values.changed);
  const submit = async () => {
    const reason = values.text('reason') ?? '';
    await form.send(
      reason.length < 5 ? { reason: 'Say why it is cancelled, in at least 5 characters.' } : {},
      () => cancelDisposition(request.id, reason),
      () => onDone('The request is cancelled.'),
    );
  };
  return (
    <StepForm
      formId={formId}
      title={title}
      intro="It stays on file. What was already carried out stays so, and the other items can be asked for again."
      form={form}
      labels={{ reason: 'Reason' }}
      submitLabel="Cancel the request"
      failure="The request was not cancelled"
      danger
      onSubmit={() => void submit()}
      onCancel={onCancel}
    >
      <TextField
        id={fieldId(formId, 'reason')}
        label="Reason"
        isRequired
        multiline
        rows={3}
        value={values.v('reason')}
        onChange={values.set('reason')}
        maxLength={500}
        error={form.errors.reason}
      />
    </StepForm>
  );
}

/** The one form open. */
function StepBody(props: StepProps) {
  switch (props.offered.step) {
    case 'signOffAsCaseOfficer':
      return <SignOffStep {...props} />;
    case 'recordProsecutor':
      return <ProsecutorStep {...props} />;
    case 'approve':
    case 'deny':
      return <DecideStep {...props} />;
    case 'carryOut':
      return <CarryOutStep {...props} />;
    case 'change':
      return <ChangeStep {...props} />;
    case 'remove':
      return <RemoveStep {...props} />;
    case 'cancel':
      return <CancelStep {...props} />;
  }
}
