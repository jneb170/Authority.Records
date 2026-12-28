// What keeps evidence (roadmap 1.11, D11, D12 and D24; PR 10b): on an item's page every hold over it and how long it is kept, by which
// rules; on an incident's page the holds that report gives. Whoever holds evidence.hold places one, lifts one somebody placed, and
// releases the two that never end by themselves: a voided report's, and a prosecution's once it is over. Each hold is told as the
// server tells it to this reader: a report they may not see is "a related report", and an order of the register a legal hold.
import { useId, useRef, useState, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import type { AgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { fieldId } from '../../components/form';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { todayIn } from './actTime';
import { evidenceKeys, type EvidenceItem } from './api';
import { formatDate, personText } from './display';
import type { Errors } from './formErrors';
import {
  itemHoldsQuery,
  liftHold,
  placeHold,
  releaseHold,
  reportHoldsQuery,
  type Hold,
  type HoldRelease,
  type HoldTarget,
  type Retention,
} from './holdApi';
import {
  holdReasonLabels,
  ownerTypeLabels,
  placeableReasons,
  retentionRuleText,
  type HoldReason,
  type HoldReleaseKind,
} from './labels';
import { StepForm } from './StepForm';
import { useFormSend } from './useFormSend';
import { useFormValues } from './useFormValues';
import styles from './evidence.module.css';
import { Dd } from '../../components/Value';

/** The longest texts a hold takes (EvidenceHold). */
const max = { court: 200, number: 100, words: 500 };
const minWords = 5;

type ReleaseKind = 'VoidedReport' | 'ProsecutionConcluded';

/** The one form open at a time: placing a hold, lifting one, or releasing what a report gives. */
type OpenForm =
  | { act: 'place' }
  | { act: 'lift'; hold: Hold }
  | { act: 'release'; kind: ReleaseKind; ownerType: string; ownerId: string };

const releaseOf: Partial<Record<HoldReason, ReleaseKind>> = {
  ReportVoided: 'VoidedReport',
  ProsecutionPending: 'ProsecutionConcluded',
};

const releaseButton: Record<ReleaseKind, string> = {
  VoidedReport: 'Release the voided report’s evidence',
  ProsecutionConcluded: 'Record that the prosecution is over',
};

/** An item's holds and how long it is kept. */
export function ItemHolds({ item, settings }: { item: EvidenceItem; settings: AgencySettings }) {
  const [includeLifted, setIncludeLifted] = useState(false);
  const { data, error, isPlaceholderData } = useQuery(itemHoldsQuery(item.id, includeLifted));
  return (
    <HoldsCard
      title="Holds and how long it is kept"
      headingId="evidence-holds-title"
      headingLevel="page"
      target={item.status === 'Disposed' ? undefined : { itemId: item.id }}
      placeLabel="Place a hold on this item"
      placeIntro="Nothing lets the item go while it is held. Its sign-offs and any approval to dispose of it are set aside."
      settings={settings}
      holds={data?.holds}
      error={error}
      none={item.status === 'Disposed' ? 'Its custody has ended: nothing holds it.' : 'Nothing holds it.'}
      includeLifted={includeLifted}
      isReadingLifted={includeLifted && isPlaceholderData}
      onIncludeLifted={setIncludeLifted}
    >
      {data?.retention && <RetentionFacts retention={data.retention} reviewOn={item.reviewOn} />}
    </HoldsCard>
  );
}

/** What a report holds, beside its Property section. */
export function ReportHolds(props: ReportHoldsProps) {
  // A form open for one report never goes on to another that the page moves to.
  return <HoldsOfReport key={`${props.ownerType} ${props.ownerId}`} {...props} />;
}

interface ReportHoldsProps {
  ownerType: string;
  ownerId: string;
  settings: AgencySettings;
}

function HoldsOfReport({ ownerType, ownerId, settings }: ReportHoldsProps) {
  const [includeLifted, setIncludeLifted] = useState(false);
  const { data, error, isPlaceholderData } = useQuery(reportHoldsQuery(ownerType, ownerId, includeLifted));
  const derived: { reason: HoldReason; text: string }[] = [
    ...(data?.voidedReportHeld
      ? [
          {
            reason: 'ReportVoided' as const,
            text: 'The report is voided: its evidence is held until someone releases it.',
          },
        ]
      : []),
    ...(data?.prosecutionPending
      ? [
          {
            reason: 'ProsecutionPending' as const,
            text: 'It leads to a prosecution that nobody has recorded as over, which holds its evidence.',
          },
        ]
      : []),
  ];
  return (
    <HoldsCard
      title="Evidence holds"
      headingId="sec-evidence-holds"
      headingLevel="section"
      target={{ ownerType, ownerId }}
      placeLabel="Hold this report’s evidence"
      placeIntro="It holds every item of evidence on this report, those taken in later too."
      settings={settings}
      holds={data?.holds}
      derived={derived.map((d) => ({ ...d, ownerType, ownerId }))}
      releases={data?.releases}
      error={error}
      none="No hold is placed on this report’s evidence. An open report or case holds it by itself."
      includeLifted={includeLifted}
      isReadingLifted={includeLifted && isPlaceholderData}
      onIncludeLifted={setIncludeLifted}
    />
  );
}

function HoldsCard({
  title,
  headingId,
  headingLevel,
  target,
  placeLabel,
  placeIntro,
  settings,
  holds,
  derived = [],
  releases = [],
  error,
  none,
  includeLifted,
  isReadingLifted,
  onIncludeLifted,
  children,
}: {
  title: string;
  headingId: string;
  headingLevel: 'page' | 'section';
  /** What a new hold is placed on; undefined where none may be. */
  target: HoldTarget | undefined;
  placeLabel: string;
  placeIntro: string;
  settings: AgencySettings;
  holds: Hold[] | undefined;
  derived?: { reason: HoldReason; text: string; ownerType: string; ownerId: string }[];
  releases?: HoldRelease[] | undefined;
  error: unknown;
  none: string;
  includeLifted: boolean;
  /** The ended ones were asked for and are not read yet. */
  isReadingLifted: boolean;
  onIncludeLifted: (include: boolean) => void;
  children?: ReactNode;
}) {
  const user = useCurrentUser();
  const mayHold = hasPermission(user, Permissions.evidenceHold);
  const queryClient = useQueryClient();
  const [open, setOpen] = useState<OpenForm>();
  const [done, setDone] = useState<string>();
  const doneRef = useRef<HTMLDivElement>(null);
  const placeButton = useRef<HTMLButtonElement>(null);
  const when = (utc: string) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);

  const recorded = async (text: string) => {
    // The item's own reads too: a hold sets aside what was signed off and approved.
    await queryClient.invalidateQueries({ queryKey: evidenceKeys.all });
    setOpen(undefined);
    setDone(text);
    requestAnimationFrame(() => doneRef.current?.focus());
  };
  const [closedBy, setClosedBy] = useState<string>();
  const start = (form: OpenForm, buttonId?: string) => {
    setDone(undefined);
    setClosedBy(buttonId);
    setOpen(form);
  };
  const close = () => {
    setOpen(undefined);
    requestAnimationFrame(() => (closedBy ? document.getElementById(closedBy) : placeButton.current)?.focus());
  };

  const inForce = holds?.filter((h) => !h.lift) ?? [];
  const lifted = holds?.filter((h) => h.lift) ?? [];
  // The conclusion that stands: the last one recorded, which is recorded again to put it right. One pending has its own button.
  const concluded = derived.some((d) => d.reason === 'ProsecutionPending')
    ? undefined
    : releases.find((r) => r.kind === 'ProsecutionConcluded');
  const againId = `${headingId}-conclude-again`;
  return (
    <section className={styles.card} aria-labelledby={headingId}>
      <h2
        id={headingId}
        tabIndex={headingLevel === 'section' ? -1 : undefined}
        className={`${styles.cardTitle} ${styles.anchorTarget}`}
      >
        {title}
      </h2>
      <div ref={doneRef} tabIndex={-1}>
        {done && (
          <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
            {done}
          </StatusMessage>
        )}
      </div>
      {/* Beside what was read before, not in its place: a form open there keeps what was typed. */}
      {Boolean(error) && <ProblemMessage error={error} action="Could not load the holds" />}
      {!holds ? (
        !error && (
          <p aria-busy="true" className={styles.muted}>
            Loading the holds…
          </p>
        )
      ) : (
        <div className={styles.stack}>
          {inForce.length === 0 && derived.length === 0 ? (
            <p>{none}</p>
          ) : (
            <ul className={styles.chain} aria-label="Holds in force">
              {derived.map((d) => {
                const kind = releaseOf[d.reason];
                const id = `${headingId}-release-${d.reason}`;
                return (
                  <li key={d.reason} className={styles.event}>
                    <span className={styles.eventKind}>{holdReasonLabels[d.reason]}</span>
                    <p>{d.text}</p>
                    {mayHold && kind && !open && (
                      <div className={styles.actions}>
                        <Button id={id} variant="quiet" onPress={() => start({ act: 'release', kind, ...d }, id)}>
                          {releaseButton[kind]}
                        </Button>
                      </div>
                    )}
                  </li>
                );
              })}
              {inForce.map((hold, index) => {
                const id = `${headingId}-hold-${index}`;
                const kind = releaseOf[hold.reason];
                const from =
                  hold.ownerType && hold.ownerId ? { ownerType: hold.ownerType, ownerId: hold.ownerId } : null;
                return (
                  <HoldEntry key={hold.holdId ?? `${hold.reason}-${index}`} hold={hold} when={when}>
                    {mayHold && !open && hold.holdId && (
                      <Button
                        id={id}
                        variant="quiet"
                        onPress={() => start({ act: 'lift', hold }, id)}
                        aria-label={`Lift the hold: ${holdReasonLabels[hold.reason]}`}
                      >
                        Lift
                      </Button>
                    )}
                    {mayHold && !open && !hold.holdId && kind && from && (
                      <Button id={id} variant="quiet" onPress={() => start({ act: 'release', kind, ...from }, id)}>
                        {releaseButton[kind]}
                      </Button>
                    )}
                  </HoldEntry>
                );
              })}
            </ul>
          )}
          {children}
          {includeLifted && (
            <div>
              <h3 className={styles.subformTitle}>Ended</h3>
              {isReadingLifted ? (
                <p aria-busy="true" className={styles.muted}>
                  Loading the ended ones…
                </p>
              ) : lifted.length === 0 && releases.length === 0 ? (
                <p className={styles.muted}>None has ended.</p>
              ) : (
                <ul className={styles.chain} aria-label="Holds that have ended">
                  {lifted.map((hold) => (
                    <HoldEntry key={hold.holdId} hold={hold} when={when} />
                  ))}
                  {releases.map((r) => (
                    <li key={r.id} className={styles.event}>
                      <ReleaseText release={r} when={when} />
                      {mayHold && !open && r === concluded && target && 'ownerType' in target && (
                        <div className={styles.actions}>
                          <Button
                            id={againId}
                            variant="quiet"
                            onPress={() => start({ act: 'release', kind: 'ProsecutionConcluded', ...target }, againId)}
                          >
                            Record its end again
                          </Button>
                        </div>
                      )}
                    </li>
                  ))}
                </ul>
              )}
            </div>
          )}
          {open?.act === 'place' && target && (
            <PlaceForm
              title={placeLabel}
              intro={placeIntro}
              target={target}
              onDone={() => recorded('The hold is placed.')}
              onCancel={close}
            />
          )}
          {open?.act === 'lift' && (
            <LiftForm hold={open.hold} onDone={() => recorded('The hold is lifted.')} onCancel={close} />
          )}
          {open?.act === 'release' && (
            <ReleaseForm
              kind={open.kind}
              ownerType={open.ownerType}
              ownerId={open.ownerId}
              today={todayIn(settings.timeZoneId)}
              onDone={() =>
                recorded(
                  open.kind === 'VoidedReport'
                    ? 'The voided report no longer holds its evidence.'
                    : 'The end of the prosecution is recorded.',
                )
              }
              onCancel={close}
            />
          )}
          {mayHold && !open && (
            <div className={styles.actions}>
              {target && (
                <Button ref={placeButton} onPress={() => start({ act: 'place' })}>
                  {placeLabel}
                </Button>
              )}
              <CheckboxField label="Show the ended ones" isSelected={includeLifted} onChange={onIncludeLifted} />
            </div>
          )}
        </div>
      )}
    </section>
  );
}

function HoldEntry({ hold, when, children }: { hold: Hold; when: (utc: string) => string; children?: ReactNode }) {
  return (
    <li className={hold.lift ? `${styles.event} ${styles.eventCorrected}` : styles.event}>
      <span className={styles.eventKind}>{holdReasonLabels[hold.reason]}</span>
      {hold.onUnseenReport ? (
        <p>From a related report.</p>
      ) : (
        hold.ownerType &&
        hold.ownerId && (
          <p>
            From the <ReportName ownerType={hold.ownerType} ownerId={hold.ownerId} />.
          </p>
        )
      )}
      {(hold.court || hold.orderNumber) && <p>{[hold.court, hold.orderNumber].filter(Boolean).join(', ')}</p>}
      {hold.note && <p className={styles.prewrap}>{hold.note}</p>}
      {hold.placedAtUtc && (
        <p className={styles.muted}>
          Placed {when(hold.placedAtUtc)} by {personText(hold.placedByName)}
        </p>
      )}
      {hold.lift && <ReleaseText release={hold.lift} when={when} />}
      {children && <div className={styles.actions}>{children}</div>}
    </li>
  );
}

function ReportName({ ownerType, ownerId }: { ownerType: string; ownerId: string }) {
  const words = `${(ownerTypeLabels[ownerType] ?? 'related').toLowerCase()} report`;
  switch (ownerType) {
    case 'Incident':
      return (
        <Link to="/incidents/$incidentId" params={{ incidentId: ownerId }}>
          {words}
        </Link>
      );
    case 'Arrest':
      return (
        <Link to="/arrests/$arrestId" params={{ arrestId: ownerId }}>
          {words}
        </Link>
      );
    case 'Citation':
      return (
        <Link to="/citations/$citationId" params={{ citationId: ownerId }}>
          {words}
        </Link>
      );
    default:
      return <>{words}</>;
  }
}

const releaseWords: Record<HoldReleaseKind, string> = {
  Lifted: 'Lifted',
  VoidedReport: 'Voided report released',
  ProsecutionConcluded: 'Prosecution over',
  LinkEnded: 'The link between the reports was ended',
};

function ReleaseText({ release: r, when }: { release: HoldRelease; when: (utc: string) => string }) {
  return (
    <>
      <p>
        {releaseWords[r.kind as HoldReleaseKind]}
        {r.prosecutionConcludedOn && ` on ${formatDate(r.prosecutionConcludedOn)}`}
        {(r.court || r.reference) && `: ${[r.court, r.reference].filter(Boolean).join(', ')}`}
      </p>
      {r.reason && <p className={styles.prewrap}>{r.reason}</p>}
      <p className={styles.muted}>
        Recorded {when(r.recordedAtUtc)} by {personText(r.recordedByName)}
      </p>
    </>
  );
}

/** How long the item is kept and why (D12): the agency's rules, what the state's law asks besides, and the first day. */
export function RetentionFacts({ retention, reviewOn }: { retention: Retention; reviewOn?: string | null }) {
  return (
    <dl className={styles.facts}>
      <div className={`${styles.fact} ${styles.factWide}`}>
        <dt>Kept until</dt>
        <Dd>
          {retention.eligibleOn ? (
            `${formatDate(retention.eligibleOn)}, if nothing holds it then`
          ) : (
            <span className={styles.ruleText}>
              No day can be given: something that keeps it has not ended, it goes only on sign-offs, or a related report
              decides it whose day is not known or not shown to you.
            </span>
          )}
        </Dd>
      </div>
      {reviewOn && (
        <div className={styles.fact}>
          <dt>Look at it again</dt>
          <Dd>{formatDate(reviewOn)}</Dd>
        </div>
      )}
      {retention.rules.length > 0 && (
        <div className={`${styles.fact} ${styles.factWide}`}>
          <dt>The agency’s rules</dt>
          {retention.rules.map((rule) => (
            <Dd key={rule} className={styles.ruleText}>
              {retentionRuleText(rule)}
            </Dd>
          ))}
        </div>
      )}
      {retention.law.length > 0 && (
        <div className={`${styles.fact} ${styles.factWide}`}>
          <dt>The law</dt>
          {retention.law.map((law) => (
            <Dd key={law} className={styles.ruleText}>
              {law}
            </Dd>
          ))}
        </div>
      )}
    </dl>
  );
}

const holdFields: Record<string, string> = {
  reason: 'reason',
  court: 'court',
  ordernumber: 'number',
  reference: 'number',
  note: 'note',
  prosecutionconcludedon: 'concludedOn',
};
const holdCodes: Record<string, string> = {
  'evidence.hold.court': 'court',
  'evidence.hold.order-number': 'number',
  'evidence.hold.note': 'note',
};

const wordsProblem = (text: string | null, missing: string) =>
  text === null || text.length < minWords ? missing : undefined;

function PlaceForm({
  title,
  intro,
  target,
  onDone,
  onCancel,
}: {
  title: string;
  intro: string;
  target: HoldTarget;
  onDone: () => Promise<void>;
  onCancel: () => void;
}) {
  const formId = `place-hold-${useId().replace(/:/g, '')}`;
  const form = useFormSend((key) => holdFields[key], holdCodes);
  const values = useFormValues({}, form.clear);
  useReportUnsaved(values.changed);
  const id = (name: string) => fieldId(formId, name);
  const byOrder = values.v('reason') === 'CourtOrder';
  const submit = async () => {
    const found: Errors = {};
    if (!values.v('reason')) found.reason = 'Choose why the evidence is held.';
    if (byOrder && !values.text('court')) found.court = 'Name the court that ordered the evidence kept.';
    if (byOrder && !values.text('number')) found.number = 'Give the order’s or cause number.';
    const words =
      values.v('reason') === 'Other' || values.text('note')
        ? wordsProblem(values.text('note'), `Say why the evidence is held, in at least ${minWords} characters.`)
        : undefined;
    if (words) found.note = words;
    await form.send(
      found,
      () =>
        placeHold(target, {
          reason: values.v('reason') as HoldReason,
          court: byOrder ? values.text('court') : null,
          orderNumber: byOrder ? values.text('number') : null,
          note: values.text('note'),
        }),
      onDone,
    );
  };
  return (
    <StepForm
      formId={formId}
      title={title}
      intro={intro}
      form={form}
      labels={{ reason: 'Why it is held', court: 'Court', number: 'Order or cause number', note: 'Note' }}
      submitLabel="Place the hold"
      failure="The hold was not placed"
      onSubmit={() => void submit()}
      onCancel={onCancel}
    >
      <SelectField
        id={id('reason')}
        label="Why it is held"
        isRequired
        options={placeableReasons.map((r) => ({ id: r, label: holdReasonLabels[r] }))}
        selectedKey={values.v('reason') || null}
        onSelectionChange={values.set('reason')}
        placeholder="Choose a reason"
        error={form.errors.reason}
      />
      {byOrder && (
        <>
          <TextField
            id={id('court')}
            label="Court"
            isRequired
            value={values.v('court')}
            onChange={values.set('court')}
            maxLength={max.court}
            error={form.errors.court}
          />
          <TextField
            id={id('number')}
            label="Order or cause number"
            isRequired
            spellCheck={false}
            value={values.v('number')}
            onChange={values.set('number')}
            maxLength={max.number}
            error={form.errors.number}
          />
        </>
      )}
      <TextField
        id={id('note')}
        label="Note"
        isRequired={values.v('reason') === 'Other'}
        help="Shown only to those who may place holds."
        multiline
        rows={3}
        value={values.v('note')}
        onChange={values.set('note')}
        maxLength={max.words}
        error={form.errors.note}
      />
    </StepForm>
  );
}

function LiftForm({ hold, onDone, onCancel }: { hold: Hold; onDone: () => Promise<void>; onCancel: () => void }) {
  const formId = `lift-hold-${useId().replace(/:/g, '')}`;
  const form = useFormSend((key) => holdFields[key], holdCodes);
  const values = useFormValues({}, form.clear);
  useReportUnsaved(values.changed);
  const id = (name: string) => fieldId(formId, name);
  const byOrder = hold.reason === 'CourtOrder';
  const submit = async () => {
    const found: Errors = {};
    if (byOrder && !values.text('court')) found.court = 'Name the court that released the evidence.';
    if (byOrder && !values.text('number')) found.number = 'Give the releasing order’s number.';
    const words = wordsProblem(
      values.text('reason'),
      `Say why the hold is lifted, in at least ${minWords} characters.`,
    );
    if (words) found.reason = words;
    await form.send(
      found,
      () =>
        liftHold(hold.holdId ?? '', {
          reason: values.text('reason'),
          court: byOrder ? values.text('court') : null,
          orderNumber: byOrder ? values.text('number') : null,
        }),
      onDone,
    );
  };
  return (
    <StepForm
      formId={formId}
      title={`Lift the hold: ${holdReasonLabels[hold.reason]}`}
      intro={`${
        hold.ownerType
          ? 'It holds a whole report: every item of evidence on that report is let go of, not one alone. '
          : ''
      }The hold and its end stay on file. Whoever lifts it does not decide what becomes of the evidence.`}
      form={form}
      labels={{ reason: 'Reason', court: 'Court', number: 'Releasing order’s number' }}
      submitLabel="Lift the hold"
      failure="The hold was not lifted"
      onSubmit={() => void submit()}
      onCancel={onCancel}
    >
      {byOrder && (
        <>
          <TextField
            id={id('court')}
            label="Court"
            isRequired
            value={values.v('court')}
            onChange={values.set('court')}
            maxLength={max.court}
            error={form.errors.court}
          />
          <TextField
            id={id('number')}
            label="Releasing order’s number"
            isRequired
            spellCheck={false}
            value={values.v('number')}
            onChange={values.set('number')}
            maxLength={max.number}
            error={form.errors.number}
          />
        </>
      )}
      <TextField
        id={id('reason')}
        label="Reason"
        isRequired
        multiline
        rows={3}
        value={values.v('reason')}
        onChange={values.set('reason')}
        maxLength={max.words}
        error={form.errors.reason}
      />
    </StepForm>
  );
}

function ReleaseForm({
  kind,
  ownerType,
  ownerId,
  today,
  onDone,
  onCancel,
}: {
  kind: ReleaseKind;
  ownerType: string;
  ownerId: string;
  today: string;
  onDone: () => Promise<void>;
  onCancel: () => void;
}) {
  const formId = `release-hold-${useId().replace(/:/g, '')}`;
  const form = useFormSend((key) => holdFields[key], holdCodes);
  const values = useFormValues({}, form.clear);
  useReportUnsaved(values.changed);
  const id = (name: string) => fieldId(formId, name);
  const voided = kind === 'VoidedReport';
  const submit = async () => {
    const found: Errors = {};
    if (voided) {
      const words = wordsProblem(
        values.text('reason'),
        `Say why the voided report’s evidence is released, in at least ${minWords} characters.`,
      );
      if (words) found.reason = words;
    } else {
      if (!values.text('court')) found.court = 'Name the court, or the prosecutor’s office that declined the case.';
      if (!values.text('number')) found.number = 'Give the cause number, or the prosecutor’s reference.';
      if (!values.v('concludedOn')) found.concludedOn = 'Give the day the prosecution concluded.';
      else if (values.v('concludedOn') > today) found.concludedOn = 'It cannot have concluded in the future.';
    }
    await form.send(
      found,
      () =>
        releaseHold({
          kind,
          ownerType,
          ownerId,
          reason: values.text('reason'),
          court: voided ? null : values.text('court'),
          reference: voided ? null : values.text('number'),
          prosecutionConcludedOn: voided ? null : values.v('concludedOn') || null,
        }),
      onDone,
    );
  };
  return (
    <StepForm
      formId={formId}
      title={releaseButton[kind]}
      intro={
        voided
          ? `It lets go of what the voided ${(ownerTypeLabels[ownerType] ?? '').toLowerCase()} report holds, for good.`
          : `Recorded on the ${(ownerTypeLabels[ownerType] ?? '').toLowerCase()} report. A case refiled after that day holds the evidence again. ${
              ownerType === 'Incident'
                ? 'One recorded wrongly is recorded again, from the ended ones on the incident’s page: the last one stands.'
                : 'Check the day: if one is recorded wrongly, place a hold on the evidence.'
            }`
      }
      form={form}
      labels={{
        court: 'Court or prosecutor’s office',
        number: 'Cause number or reference',
        concludedOn: 'Day it concluded',
        reason: 'Reason',
      }}
      submitLabel={voided ? 'Release the evidence' : 'Record it'}
      failure="Nothing was released"
      onSubmit={() => void submit()}
      onCancel={onCancel}
    >
      {!voided && (
        <>
          <TextField
            id={id('court')}
            label="Court or prosecutor’s office"
            isRequired
            value={values.v('court')}
            onChange={values.set('court')}
            maxLength={max.court}
            error={form.errors.court}
          />
          <TextField
            id={id('number')}
            label="Cause number or reference"
            isRequired
            spellCheck={false}
            value={values.v('number')}
            onChange={values.set('number')}
            maxLength={max.number}
            error={form.errors.number}
          />
          <TextField
            id={id('concludedOn')}
            label="Day it concluded"
            type="date"
            isRequired
            value={values.v('concludedOn')}
            onChange={values.set('concludedOn')}
            error={form.errors.concludedOn}
          />
        </>
      )}
      <TextField
        id={id('reason')}
        label="Reason"
        isRequired={voided}
        multiline
        rows={3}
        value={values.v('reason')}
        onChange={values.set('reason')}
        maxLength={max.words}
        error={form.errors.reason}
      />
    </StepForm>
  );
}
