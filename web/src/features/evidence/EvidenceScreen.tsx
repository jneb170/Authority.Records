// An evidence item's page (roadmap 1.11 PRs 9, 10a and 10b; GET /api/v1/evidence/{id} and its chain): what it is as taken in, its values,
// where it is and what waits on it, the chain of custody oldest first with corrections and late entries marked, and the acts
// the user may record (by their permissions and the item's state; the server decides). A receiver or witness confirms here,
// in their own session (D5, D7). A custodian corrects an event where it stands in the chain (D6) and asks for a
// reclassification, which someone else answers (D2). What holds the item and how long it is kept (HoldsPanel), and the requests to
// dispose of it, are cards of their own. Printed from the browser, the page prints only a pointer (PrintPointer): prints of evidence
// are their own logged outputs. A tag's address (/evidence/by-tag/X) opens the item with that tag.
import { useEffect, useId, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { picklistQuery } from '../../api/lookups';
import { ApiProblem, ProblemCodes, isProblem } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DateTimeField } from '../../components/DateTimeField';
import { ErrorSummary, Form, fieldId } from '../../components/form';
import { SelectField, TextField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  byTagQuery,
  chainQuery,
  confirmAct,
  evidenceKeys,
  evidenceQuery,
  updateNotes,
  type CustodyEvent,
  type EvidenceChain,
  type EvidenceItem,
} from './api';
import { checkActTime, needsOccurrence, occurredAtIso, todayIn, type Occurrence } from './actTime';
import { CustodyActForm, actDone, valuesOf, type BatchKind } from './CustodyActForm';
import { codeLabel, endpointText, personText, valuesText, whereText, formatDate } from './display';
import { correctionOffer, mayPrintReceipt } from './chainActs';
import { CorrectionForm } from './CorrectionForm';
import { DueText, EvidencePrintPointer, ReportLink, StatusBadge, useEvidenceLabels } from './EvidenceParts';
import { ItemPrints, ReceiptButton } from './EvidencePrints';
import { destructionMethods, itemDispositionsQuery } from './dispositionApi';
import { DispositionStatusBadge } from './DispositionsScreen';
import { ItemHolds } from './HoldsPanel';
import { asFieldErrors, placeServerErrors, type Errors } from './formErrors';
import { itemOffers } from './itemActs';
import {
  attestationLabels,
  classLabel,
  dispositionKindLabels,
  identificationLabels,
  kindLabels,
  reasonLabels,
  seizureBasisLabels,
  type Identification,
} from './labels';
import { AnswerReclassification, ReclassifyForm } from './Reclassification';
import styles from './evidence.module.css';

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function EvidenceScreen({ id }: { id: string }) {
  const valid = uuid.test(id);
  const item = useQuery({ ...evidenceQuery(id), enabled: valid, refetchOnWindowFocus: true });
  const chain = useQuery({ ...chainQuery(id), enabled: valid && item.data !== undefined });
  const { data: settings, error: settingsError } = useAgencySettings();
  if (item.data && settings) return <EvidenceItemView item={item.data} chain={chain} settings={settings} />;
  if (!valid || isProblem(item.error, ProblemCodes.notFound)) return <EvidenceNotFound />;
  if (item.error) return <ProblemMessage error={item.error} action="Could not load the item" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  return <p aria-busy="true">Loading the item…</p>;
}

/** A tag typed or scanned, as an address: the item with it, once found, opens at its own address. */
export function EvidenceByTagScreen({ tag }: { tag: string }) {
  const navigate = useNavigate();
  const { data, error } = useQuery(byTagQuery(tag.toUpperCase()));
  useEffect(() => {
    if (data) void navigate({ to: '/evidence/$evidenceId', params: { evidenceId: data.id }, replace: true });
  }, [data, navigate]);
  if (error && isProblem(error, ProblemCodes.notFound)) return <EvidenceNotFound tag={tag} />;
  if (error) return <ProblemMessage error={error} action="Could not find the tag" />;
  return <p aria-busy="true">Finding tag {tag}…</p>;
}

function EvidenceNotFound({ tag }: { tag?: string }) {
  useEffect(() => {
    document.title = 'Evidence item not found — Authority Records';
  }, []);
  return (
    <>
      <PageHeader
        eyebrow="Evidence"
        title="Evidence item not found"
        meta={
          tag
            ? `No item you can open has the tag ${tag.toUpperCase()}.`
            : 'There is no item at this address that you can open.'
        }
      />
      <OtherAgencyHint />
      <Link to="/evidence" search={{}}>
        Back to the evidence list
      </Link>
    </>
  );
}

interface ChainState {
  data: EvidenceChain | undefined;
  error: unknown;
}

function EvidenceItemView({
  item,
  chain,
  settings,
}: {
  item: EvidenceItem;
  chain: ChainState;
  settings: AgencySettings;
}) {
  const user = useCurrentUser();
  const labels = useEvidenceLabels();
  const [done, setDone] = useState<string>();
  const doneRef = useRef<HTMLDivElement>(null);
  const offers = itemOffers(item, chain.data, user);
  const zone = settings.timeZoneId;
  const when = (utc: string) => formatInstant(utcInstant(utc), zone, settings.timeDisplayFormat);

  useEffect(() => {
    document.title = `Evidence ${item.tagNumber} — Authority Records`;
  }, [item.tagNumber]);

  const recorded = (text: string) => {
    setDone(text);
    // The notice takes the focus, so a keyboard or screen reader user hears what changed; the form below starts afresh.
    requestAnimationFrame(() => doneRef.current?.focus());
  };

  return (
    <>
      <EvidencePrintPointer />
      <PageHeader
        eyebrow="Evidence"
        title={`Tag ${item.tagNumber}`}
        meta={
          <span className={styles.headerActions}>
            <StatusBadge status={item.status} />
            <span>
              {labels.category(item.categoryCode)} · {reasonLabels[item.custodyReason]}
            </span>
          </span>
        }
        actions={
          <Link className={styles.secondaryLink} to="/evidence" search={{}}>
            All evidence
          </Link>
        }
      />
      <div ref={doneRef} tabIndex={-1}>
        {done && (
          <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
            {done}
          </StatusMessage>
        )}
      </div>
      <div className={styles.layout}>
        <div className={styles.column}>
          <Whereabouts item={item} chain={chain.data} settings={settings} when={when} />
          <ItemHolds item={item} settings={settings} />
          <WhatItIs item={item} when={when} />
          <ChainOfCustody item={item} chain={chain} when={when} onDone={recorded} />
        </div>
        <div className={styles.column}>
          {(offers.receive || offers.witness || offers.answerReclassification) && (
            <WaitingForYou item={item} chain={chain.data} offers={offers} settings={settings} onDone={recorded} />
          )}
          {offers.kinds.length > 0 && (
            <section className={styles.card} aria-labelledby="evidence-act-title">
              <h2 id="evidence-act-title" className={styles.cardTitle}>
                Record an act
              </h2>
              <CustodyActForm
                // Starts afresh when what it may offer changes, or the values an acceptance starts from (a submission
                // made again), not on every new version (a note saved, a refetch), which would drop what the user is
                // typing; it clears itself after an act it records.
                key={`${item.status}|${offers.kinds.join(',')}|${Object.values(valuesOf(item)).join('|')}`}
                kinds={offers.kinds}
                target={{ itemIds: [item.id] }}
                item={item}
                settings={settings}
                label={`Record an act on tag ${item.tagNumber}`}
                onRecorded={(_, kind: BatchKind) => recorded(`Tag ${item.tagNumber} ${actDone[kind]}.`)}
              />
            </section>
          )}
          <ItemDispositions item={item} />
          {offers.reclassify && (
            <Reclassify
              item={item}
              settings={settings}
              onAsked={() =>
                recorded(`Asked to reclassify tag ${item.tagNumber}: someone else who may approve it confirms it.`)
              }
            />
          )}
          <ItemPrints user={user} itemId={item.id} tag={item.tagNumber} />
          <Notes item={item} canEdit={offers.canEditNotes} onSaved={() => recorded('The notes are saved.')} />
        </div>
      </div>
    </>
  );
}

/** The requests to dispose of the item, or to keep it, and the way to ask for one while none is open. */
function ItemDispositions({ item }: { item: EvidenceItem }) {
  const user = useCurrentUser();
  const { data, error } = useQuery(itemDispositionsQuery(item.id));
  const requests = data?.items ?? [];
  // Asking stays offered beside an open request: the item may have been taken off that one. The server refuses it while it is still on one.
  const mayAsk = hasPermission(user, Permissions.evidenceCustody) && item.status !== 'Disposed' && !item.disposedKind;
  if (data && requests.length === 0 && !mayAsk) return null;
  return (
    <section className={styles.card} aria-labelledby="evidence-dispositions-title">
      <h2 id="evidence-dispositions-title" className={styles.cardTitle}>
        Disposition requests
      </h2>
      {error ? (
        <ProblemMessage error={error} action="Could not load the requests" />
      ) : !data ? (
        <p aria-busy="true" className={styles.muted}>
          Loading the requests…
        </p>
      ) : requests.length === 0 ? (
        <p className={styles.muted}>Nobody has asked to dispose of this item.</p>
      ) : (
        <ul className={styles.chain}>
          {requests.map((r) => (
            <li key={r.id} className={styles.eventHead}>
              <Link
                to="/evidence/dispositions/$dispositionId"
                params={{ dispositionId: r.id }}
                className={styles.targetLink}
              >
                Request {r.recordNumber}: {dispositionKindLabels[r.kind].toLowerCase()}
              </Link>
              <DispositionStatusBadge status={r.status} />
            </li>
          ))}
        </ul>
      )}
      {mayAsk && (
        <div className={styles.actions}>
          <Link className={styles.secondaryLink} to="/evidence/dispositions/new" search={{ tag: item.tagNumber }}>
            Ask to dispose of it or keep it
          </Link>
        </div>
      )}
    </section>
  );
}

/** Asking to reclassify the item, behind a button: it is rare, and its form is long. */
function Reclassify({
  item,
  settings,
  onAsked,
}: {
  item: EvidenceItem;
  settings: AgencySettings;
  onAsked: () => void;
}) {
  const [open, setOpen] = useState(false);
  const button = useRef<HTMLButtonElement>(null);
  return (
    <section className={styles.card} aria-labelledby="evidence-reclassify-title">
      <h2 id="evidence-reclassify-title" className={styles.cardTitle}>
        Reclassify
      </h2>
      {open ? (
        <ReclassifyForm
          item={item}
          settings={settings}
          onAsked={onAsked}
          onCancel={() => {
            setOpen(false);
            requestAnimationFrame(() => button.current?.focus());
          }}
        />
      ) : (
        <div className={styles.actions}>
          <Button ref={button} onPress={() => setOpen(true)}>
            Ask to change its category or class
          </Button>
        </div>
      )}
    </section>
  );
}

function Fact({ label, children, wide }: { label: string; children: ReactNode; wide?: boolean }) {
  return (
    <div className={wide ? `${styles.fact} ${styles.factWide}` : styles.fact}>
      <dt>{label}</dt>
      <dd>{children}</dd>
    </div>
  );
}

/** Where the item is, who has it, what it waits for, and the report it was taken in from. */
function Whereabouts({
  item,
  chain,
  settings,
  when,
}: {
  item: EvidenceItem;
  chain: EvidenceChain | undefined;
  settings: AgencySettings;
  when: (utc: string) => string;
}) {
  const user = useCurrentUser();
  const labels = useEvidenceLabels();
  const event = (id: string | null) => chain?.events.find((e) => e.id === id);
  const witnessEvent = event(item.pendingWitnessEventId);
  const handOff = event(item.pendingHandOffEventId);
  // A correction may have changed whom the hand-off goes to: its endpoints, where it re-routed it, are the ones in force.
  const handOffTo = (handOff?.correctedByEventId ? event(handOff.correctedByEventId)?.to : undefined) ?? handOff?.to;
  const missing = event(item.pendingMissingEventId);
  const reclassification = event(item.pendingReclassificationEventId);
  const holder = item.holderPartyCode
    ? endpointText(
        {
          partyCode: item.holderPartyCode,
          partyPersonName: item.holderPartyPersonName,
          partyPersonNumber: item.holderPartyPersonNumber,
          locationId: null,
          locationPath: null,
          userId: null,
          userName: null,
          userNumber: null,
        },
        labels.party,
      )
    : item.holderUserId
      ? item.holderUserId === user.userId
        ? 'You'
        : personText(item.holderUserName, item.holderUserNumber)
      : undefined;
  return (
    <section className={styles.card} aria-labelledby="evidence-where-title">
      <h2 id="evidence-where-title" className={styles.cardTitle}>
        Where it is
      </h2>
      <dl className={styles.facts}>
        <Fact label="Now" wide>
          {whereText(item, labels.party, user.userId)}
        </Fact>
        {holder && <Fact label="Held by">{holder}</Fact>}
        {item.dueOn && (
          <Fact label="Due back">
            <DueText dueOn={item.dueOn} status={item.status} today={todayIn(settings.timeZoneId)} />
          </Fact>
        )}
        {item.pendingReceiverUserId && (
          <Fact label="Waiting for">
            {item.pendingReceiverUserId === user.userId
              ? 'You, to record receiving it'
              : handOffTo && handOffTo.userId === item.pendingReceiverUserId
                ? `${endpointText(handOffTo, labels.party)}, to record receiving it`
                : 'The person it was handed to, to record receiving it'}
          </Fact>
        )}
        {item.pendingWitnessUserId && (
          <Fact label="Witness">
            {item.pendingWitnessUserId === user.userId
              ? 'You, to confirm'
              : `${witnessEvent ? personText(witnessEvent.witnessName, witnessEvent.witnessNumber) : 'The witness named'}, to confirm`}
          </Fact>
        )}
        {missing && (
          <Fact label="Reported missing" wide>
            {when(missing.occurredAtUtc)} by {personText(missing.recordedByName, missing.recordedByNumber)}: waiting for
            a second person to confirm it.
          </Fact>
        )}
        {item.pendingReclassificationEventId && (
          <Fact label="Reclassification" wide>
            Asked for
            {reclassification &&
              ` on ${when(reclassification.occurredAtUtc)} by ${personText(reclassification.recordedByName, reclassification.recordedByNumber)}`}
            : waiting for someone else to confirm it.
          </Fact>
        )}
        <Fact label="Taken in from">
          <ReportLink ownerType={item.ownerType} ownerId={item.ownerId} itemNumber={item.reportItemNumber} />
        </Fact>
        {/* The server's time of the submission, not the time entered for it (the chain shows that): retention counts from it. */}
        <Fact label="Submitted by">
          {personText(item.submittedByName, item.submittedByNumber)}, recorded {when(item.submittedAtUtc)}
        </Fact>
      </dl>
    </section>
  );
}

/** The item as taken in (its intake copy), its class and its values. */
function WhatItIs({ item, when }: { item: EvidenceItem; when: (utc: string) => string }) {
  const user = useCurrentUser();
  const labels = useEvidenceLabels();
  const descriptions = useQuery({
    ...picklistQuery('PropertyDescription'),
    enabled: hasPermission(user, Permissions.picklistRead),
  });
  const copy = item.intakeCopy;
  const description = descriptions.data?.find((d) => d.value === copy.propertyDescriptionCode)?.label;
  const what = [copy.make, copy.model].filter(Boolean).join(' ');
  return (
    <section className={styles.card} aria-labelledby="evidence-what-title">
      <h2 id="evidence-what-title" className={styles.cardTitle}>
        What it is
      </h2>
      <dl className={styles.facts}>
        <Fact label="Property" wide>
          {[what, description ?? `Property description ${copy.propertyDescriptionCode}`].filter(Boolean).join(', ')}
        </Fact>
        {copy.description && (
          <Fact label="Description" wide>
            <span className={styles.prewrap}>{copy.description}</span>
          </Fact>
        )}
        {copy.serialNumberAsMarked && (
          <Fact label="Serial as marked">
            <span className={styles.mono}>{copy.serialNumberAsMarked}</span>
          </Fact>
        )}
        {copy.ownerAppliedNumberAsMarked && (
          <Fact label="Owner-applied number">
            <span className={styles.mono}>{copy.ownerAppliedNumberAsMarked}</span>
          </Fact>
        )}
        {copy.caliber && <Fact label="Caliber">{copy.caliber}</Fact>}
        {copy.color && <Fact label="Color">{copy.color}</Fact>}
        {copy.size && <Fact label="Size">{copy.size}</Fact>}
        {copy.vehicleDetailsWithheld && (
          <Fact label="Vehicle details" wide>
            Withheld: your role cannot read vehicle records.
          </Fact>
        )}
        <Fact label="Category">{labels.category(item.categoryCode)}</Fact>
        <Fact label="Held as">{reasonLabels[item.custodyReason]}</Fact>
        <Fact label="Retention class">{classLabel(item.retentionClass)}</Fact>
        <Fact label="Values" wide>
          {valuesText(item, labels.packaging)}
        </Fact>
        {item.seizureBasis && <Fact label="Seized under">{seizureBasisLabels[item.seizureBasis]}</Fact>}
        {item.isFromPawnshop != null && <Fact label="From a pawnshop">{item.isFromPawnshop ? 'Yes' : 'No'}</Fact>}
        <Fact label="Copied from the report">{when(copy.copiedAtUtc)}</Fact>
      </dl>
    </section>
  );
}

/** Every event, oldest first: a late entry and a correction say so in words, and what a correction set aside is marked. */
function ChainOfCustody({
  item,
  chain,
  when,
  onDone,
}: {
  item: EvidenceItem;
  chain: ChainState;
  when: (utc: string) => string;
  onDone: (text: string) => void;
}) {
  const labels = useEvidenceLabels();
  const user = useCurrentUser();
  // One event is corrected at a time.
  const [correcting, setCorrecting] = useState<string>();
  const events = [...(chain.data?.events ?? [])].sort((a, b) => a.sequence - b.sequence);
  const bySequence = (id: string | null) => events.find((e) => e.id === id)?.sequence;
  return (
    <section className={styles.card} aria-labelledby="evidence-chain-title">
      <h2 id="evidence-chain-title" className={styles.cardTitle}>
        Chain of custody
      </h2>
      {chain.error ? (
        <ProblemMessage error={chain.error} action="Could not load the chain of custody" />
      ) : !chain.data ? (
        <p aria-busy="true" className={styles.muted}>
          Loading the chain…
        </p>
      ) : (
        <ol className={styles.chain} aria-labelledby="evidence-chain-title">
          {events.map((e) => {
            const offer = correctionOffer(e, events, user);
            const receipt = mayPrintReceipt(e, events, item, user);
            return (
              <ChainEvent
                key={e.id}
                event={e}
                when={when}
                labels={labels}
                correctedSequence={bySequence(e.correctsEventId)}
                correction={events.find((c) => c.id === e.correctedByEventId)}
              >
                {offer && correcting === e.id ? (
                  <CorrectionForm
                    itemId={item.id}
                    event={e}
                    offer={offer}
                    onCorrected={() => {
                      setCorrecting(undefined);
                      onDone(`Event ${e.sequence} of tag ${item.tagNumber} is corrected.`);
                    }}
                    onCancel={() => {
                      setCorrecting(undefined);
                      requestAnimationFrame(() => document.getElementById(`correct-${e.id}`)?.focus());
                    }}
                  />
                ) : (
                  (offer || receipt) && (
                    <div className={styles.actions}>
                      {receipt && <ReceiptButton user={user} handOffs={[{ itemId: item.id, eventId: e.id }]} />}
                      {offer && (
                        <Button
                          id={`correct-${e.id}`}
                          variant="quiet"
                          onPress={() => setCorrecting(e.id)}
                          aria-label={`Correct event ${e.sequence}, ${kindLabels[e.kind].toLowerCase()}`}
                        >
                          Correct
                        </Button>
                      )}
                    </div>
                  )
                )}
              </ChainEvent>
            );
          })}
        </ol>
      )}
    </section>
  );
}

function ChainEvent({
  event: e,
  when,
  labels,
  correctedSequence,
  correction,
  children,
}: {
  event: CustodyEvent;
  when: (utc: string) => string;
  labels: ReturnType<typeof useEvidenceLabels>;
  correctedSequence: number | undefined;
  /** The correction of this event, if any: with no from and no to it sets the event aside, otherwise it re-routes it. */
  correction: CustodyEvent | undefined;
  /** What may be done about it. */
  children?: ReactNode;
}) {
  const from = endpointText(e.from, labels.party);
  const to = endpointText(e.to, labels.party);
  const corrected = Boolean(e.correctedByEventId);
  const setAside = corrected && (!correction || (!correction.from && !correction.to));
  return (
    <li className={setAside ? `${styles.event} ${styles.eventCorrected}` : styles.event}>
      <div className={styles.eventHead}>
        <span className={styles.muted}>{e.sequence}.</span>
        <span className={styles.eventKind}>{kindLabels[e.kind]}</span>
        <span>{when(e.occurredAtUtc)}</span>
        {e.isLateEntry && <span className={`${styles.badge} ${styles.badgeWarning}`}>Late entry</span>}
        {setAside && <span className={`${styles.badge} ${styles.badgeWarning}`}>Set aside by a correction</span>}
        {corrected && !setAside && <span className={`${styles.badge} ${styles.badgeWarning}`}>Corrected</span>}
      </div>
      <p>
        By {personText(e.recordedByName, e.recordedByNumber)}
        {e.isLateEntry && <span className={styles.muted}> · recorded {when(e.recordedAtUtc)}</span>}
      </p>
      {e.correctsEventId && <p>Corrects event {correctedSequence ?? 'earlier in the chain'}.</p>}
      {corrected && !setAside && correction && (
        <p>Corrected by event {correction.sequence}: it still counts, with the from and to that event records.</p>
      )}
      {(from || to) && (
        <p>
          {from && <>From {from}</>}
          {from && to && ' '}
          {to && (
            <>
              {from ? 'to' : 'To'} {to}
            </>
          )}
        </p>
      )}
      {e.purposeCode && <p>Purpose: {labels.purpose(e.purposeCode)}</p>}
      {e.dueOn && <p>Due back {formatDate(e.dueOn)}</p>}
      {e.externalReference && <p>Their reference: {e.externalReference}</p>}
      {e.sealIntact != null && <p>Seal {e.sealIntact ? 'intact' : 'broken, missing or not sealed'}</p>}
      {e.witnessName && <p>Witness: {personText(e.witnessName, e.witnessNumber)}</p>}
      {e.newValues && <ValuesLine after={e.newValues} before={e.oldValues} packaging={labels.packaging} />}
      {e.newClassification && (
        <p>
          Class: {labels.category(e.newClassification.categoryCode)}, {reasonLabels[e.newClassification.custodyReason]}
          {e.oldClassification && (
            <span className={styles.muted}>
              {' '}
              (was {labels.category(e.oldClassification.categoryCode)},{' '}
              {reasonLabels[e.oldClassification.custodyReason]})
            </span>
          )}
        </p>
      )}
      <DispositionDetails event={e} />
      {e.reason && <p className={styles.prewrap}>Reason: {e.reason}</p>}
      {children}
    </li>
  );
}

/** What an act that carried out a disposition says besides: the request, how, who took it and by what identification, and what was confirmed. */
function DispositionDetails({ event: e }: { event: CustodyEvent }) {
  const user = useCurrentUser();
  const methods = useQuery({
    ...picklistQuery(destructionMethods),
    enabled: Boolean(e.destructionMethodCode) && hasPermission(user, Permissions.picklistRead),
  });
  const isReturn = e.kind === 'ReleasedToOwner';
  return (
    <>
      {e.dispositionRequestId && (
        <p>
          On{' '}
          <Link to="/evidence/dispositions/$dispositionId" params={{ dispositionId: e.dispositionRequestId }}>
            its disposition request
          </Link>
        </p>
      )}
      {e.destructionMethodCode && <p>How: {codeLabel(methods.data)(e.destructionMethodCode)}</p>}
      {e.reviewOn && <p>To be looked at again on {formatDate(e.reviewOn)}</p>}
      {isReturn && (
        <p>
          Went back to{' '}
          {e.recipientNotShown ? 'someone you may not see in the name index' : (e.recipientName ?? 'its owner')}
          {'. '}
          {e.receivedByName
            ? `Taken by ${e.receivedByName}.`
            : e.wordsWithheld
              ? 'Who took it is withheld.'
              : 'They took it themselves.'}
        </p>
      )}
      {e.identificationSeen && (
        <p>Identification shown: {identificationLabels[e.identificationSeen as Identification].toLowerCase()}</p>
      )}
      {e.attestations.map((a) => (
        <p key={a}>Confirmed: {attestationLabels[a]}.</p>
      ))}
    </>
  );
}

/** An act's values, and what they were before when it changed them (an acceptance that found them as submitted says so once). */
function ValuesLine({
  after,
  before,
  packaging,
}: {
  after: NonNullable<CustodyEvent['newValues']>;
  before: CustodyEvent['oldValues'];
  packaging: (code: string) => string;
}) {
  const now = valuesText(after, packaging);
  const was = before ? valuesText(before, packaging) : undefined;
  return (
    <p>
      Values: {now}
      {was !== undefined && was !== now && <span className={styles.muted}> (were {was})</span>}
    </p>
  );
}

/**
 * A hand-off on its way to the user, or an act naming them as witness, which they confirm in their own session; or a
 * reclassification they may answer.
 */
function WaitingForYou({
  item,
  chain,
  offers,
  settings,
  onDone,
}: {
  item: EvidenceItem;
  chain: EvidenceChain | undefined;
  offers: { receive: string | undefined; witness: string | undefined; answerReclassification: string | undefined };
  settings: AgencySettings;
  onDone: (text: string) => void;
}) {
  const labels = useEvidenceLabels();
  const event = (id: string | undefined) => chain?.events.find((e) => e.id === id);
  const handOff = event(offers.receive);
  const witnessed = event(offers.witness);
  const reclassification = event(offers.answerReclassification);
  return (
    <section className={styles.card} aria-labelledby="evidence-waiting-title">
      <h2 id="evidence-waiting-title" className={styles.cardTitle}>
        Waiting for you
      </h2>
      {offers.receive && (
        <ConfirmForm
          itemId={item.id}
          eventId={offers.receive}
          settings={settings}
          title="Record receiving it"
          text={
            handOff
              ? `${personText(handOff.recordedByName, handOff.recordedByNumber)} ${handOff.kind === 'CheckedOut' ? 'checked it out' : 'handed it'} to you${handOff.from ? ` from ${endpointText(handOff.from, labels.party)}` : ''}. Record receiving it once it is in your hands.`
              : 'It is on its way to you. Record receiving it once it is in your hands.'
          }
          button="I have received it"
          onDone={() => onDone(`Tag ${item.tagNumber} received: you have it.`)}
        />
      )}
      {offers.witness && (
        <ConfirmForm
          itemId={item.id}
          eventId={offers.witness}
          settings={settings}
          title="Confirm as witness"
          text={
            witnessed?.kind === 'Destroyed'
              ? `${personText(witnessed.recordedByName, witnessed.recordedByNumber)} recorded that this item was destroyed and named you as the witness. Confirm it only if you saw it destroyed: its custody then ends, and cannot be brought back.`
              : witnessed
                ? `${personText(witnessed.recordedByName, witnessed.recordedByNumber)} named you as witness of: ${kindLabels[witnessed.kind].toLowerCase()}, ${valuesText(witnessed.newValues ?? item, labels.packaging)}. Confirm only what you saw.`
                : 'You are named as witness. Confirm only what you saw.'
          }
          button={witnessed?.kind === 'Destroyed' ? 'I saw it destroyed' : 'I witnessed it'}
          onDone={() => onDone(`Your confirmation as witness of tag ${item.tagNumber} is recorded.`)}
        />
      )}
      {reclassification && (
        <AnswerReclassification
          item={item}
          request={reclassification}
          onAnswered={(confirmed) =>
            onDone(`Tag ${item.tagNumber}: the reclassification is ${confirmed ? 'confirmed' : 'declined'}.`)
          }
        />
      )}
    </section>
  );
}

function ConfirmForm({
  itemId,
  eventId,
  settings,
  title,
  text,
  button,
  onDone,
}: {
  itemId: string;
  eventId: string;
  settings: AgencySettings;
  title: string;
  text: string;
  button: string;
  onDone: () => void;
}) {
  const formId = `evidence-confirm-${useId().replace(/:/g, '')}`;
  const queryClient = useQueryClient();
  const zone = settings.timeZoneId;
  const [whenText, setWhen] = useState('');
  const [occurrence, setOccurrence] = useState<Occurrence>('');
  const [reason, setReason] = useState('');
  const [errors, setErrors] = useState<Errors>({});
  const [other, setOther] = useState<string[]>([]);
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const [submitCount, setSubmitCount] = useState(0);
  useReportUnsaved(whenText !== '' || reason.trim() !== '');
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setProblem(undefined);
    setOther([]);
    const time = checkActTime(whenText, occurrence, reason, zone, settings);
    const found: Errors = time ? { [time.field]: time.message } : {};
    setErrors(found);
    setSubmitCount((n) => n + 1);
    if (time) return;
    setBusy(true);
    try {
      await confirmAct(
        itemId,
        eventId,
        occurredAtIso(whenText, occurrence, zone, settings) ?? null,
        reason.trim() || null,
      );
      await queryClient.invalidateQueries({ queryKey: evidenceKeys.all });
      onDone();
    } catch (e) {
      const placed = placeServerErrors(
        e,
        (key) => ({ occurredat: 'when', occurredatutc: 'when', reason: 'reason' })[key],
        {
          'evidence.reason-required': 'reason',
          'evidence.occurred-order': 'when',
        },
      );
      if (placed) {
        setErrors(placed.errors);
        setOther(placed.other);
      } else setProblem(e);
    } finally {
      setBusy(false);
    }
  };
  const id = (name: string) => fieldId(formId, name);
  return (
    <Form id={formId} label={title} onSubmit={(e) => void submit(e)} className={styles.actForm}>
      <h3 className={styles.subformTitle}>{title}</h3>
      <p>{text}</p>
      <ErrorSummary
        formId={formId}
        errors={asFieldErrors(errors)}
        labels={{ when: 'When it happened', whenChoice: 'Which time', reason: 'Reason' }}
        other={other}
        submitCount={submitCount}
      />
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Nothing was recorded" onDismiss={() => setProblem(undefined)} />
      )}
      <DateTimeField
        id={id('when')}
        label="When it happened"
        description={`Leave blank for now. In ${zone}.`}
        value={whenText}
        onChange={(x) => {
          setWhen(x);
          setOccurrence('');
        }}
        timeZone={zone}
        error={errors.when}
      />
      {needsOccurrence(whenText, zone, settings) && (
        <SelectField
          // A new time asks afresh which of the repeated hour's two it was.
          key={whenText}
          id={id('whenChoice')}
          label="Which time"
          isRequired
          options={[
            { id: 'earlier', label: 'The first time (daylight saving time)' },
            { id: 'later', label: 'The second time (standard time)' },
          ]}
          selectedKey={occurrence || undefined}
          onSelectionChange={(key) => setOccurrence(key as Occurrence)}
          error={errors.whenChoice}
        />
      )}
      {whenText && (
        <TextField
          id={id('reason')}
          label="Reason"
          description="Needed when it is recorded more than 15 minutes after it happened."
          multiline
          rows={2}
          value={reason}
          onChange={setReason}
          maxLength={500}
          error={errors.reason}
        />
      )}
      <div className={styles.formActions}>
        <Button type="submit" variant="primary" isDisabled={busy} isPending={busy}>
          {button}
        </Button>
      </div>
    </Form>
  );
}

/** The item's notes: never in an event (D4), so they may change; the version guards against two editors at once. */
function Notes({ item, canEdit, onSaved }: { item: EvidenceItem; canEdit: boolean; onSaved: () => void }) {
  const queryClient = useQueryClient();
  const [editing, setEditing] = useState(false);
  const [value, setValue] = useState(item.notes ?? '');
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const editButton = useRef<HTMLButtonElement>(null);
  useReportUnsaved(editing && value !== (item.notes ?? ''));
  if (!canEdit && !item.notes) return null;
  const save = async (event: FormEvent) => {
    event.preventDefault();
    setProblem(undefined);
    setBusy(true);
    try {
      await updateNotes(item.id, value.trim() || null, item.version);
      await queryClient.invalidateQueries({ queryKey: evidenceKeys.detail(item.id) });
      setEditing(false);
      onSaved();
    } catch (e) {
      // Changed meanwhile (another act or editor): the item is read again; what was typed stays to be saved over it.
      if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency)
        void queryClient.invalidateQueries({ queryKey: evidenceKeys.detail(item.id) });
      setProblem(e);
    } finally {
      setBusy(false);
    }
  };
  return (
    <section className={styles.card} aria-labelledby="evidence-notes-title">
      <h2 id="evidence-notes-title" className={styles.cardTitle}>
        Notes
      </h2>
      {problem !== undefined && (
        <ProblemMessage error={problem} action="The notes were not saved" onDismiss={() => setProblem(undefined)} />
      )}
      {editing ? (
        <Form id="evidence-notes" label="Notes" onSubmit={(e) => void save(e)} className={styles.actForm}>
          <TextField
            label="Notes"
            help="For the custodians. Not part of the chain of custody."
            multiline
            rows={4}
            value={value}
            onChange={setValue}
            maxLength={2000}
          />
          <div className={styles.formActions}>
            <Button type="submit" variant="primary" isDisabled={busy} isPending={busy}>
              Save the notes
            </Button>
            <Button
              variant="quiet"
              onPress={() => {
                setEditing(false);
                setValue(item.notes ?? '');
                setProblem(undefined);
                requestAnimationFrame(() => editButton.current?.focus());
              }}
              isDisabled={busy}
            >
              Cancel
            </Button>
          </div>
        </Form>
      ) : (
        <>
          {item.notes ? <p className={styles.prewrap}>{item.notes}</p> : <p className={styles.muted}>No notes.</p>}
          {canEdit && (
            <div className={styles.actions}>
              <Button
                ref={editButton}
                onPress={() => {
                  setValue(item.notes ?? '');
                  setEditing(true);
                }}
              >
                Edit the notes
              </Button>
            </div>
          )}
        </>
      )}
    </section>
  );
}
