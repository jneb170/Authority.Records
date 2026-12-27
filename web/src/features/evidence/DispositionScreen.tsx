// A disposition request (roadmap 1.11, D14 to D18; PR 10b; GET /api/v1/evidence-dispositions/{id}): what is asked for, each item with what
// it still needs, who signed off and decided and whether that still counts, what was carried out, and the steps the user may take
// (DispositionSteps). What a reader may not know is told by the server and said here in words: an item, an order or a recipient out
// of their sight. Eligibility, holds and the separation of duties are the server's; the screen shows its answers.
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { picklistQuery } from '../../api/lookups';
import { ProblemCodes, isProblem } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { codeLabel, formatDate, personText, tagOnlyWhere } from './display';
import {
  destructionMethods,
  dispositionQuery,
  seenItems,
  type Disposition,
  type DispositionItem,
  type DispositionTerms,
  type TagOnlyDispositionItem,
} from './dispositionApi';
import { isOpen, leavesProsecutorToOthers, waitsOnLegalHold, whyNoDecision } from './offeredSteps';
import { DispositionSteps, MergedRecipient } from './DispositionSteps';
import { goesToAParty, termsLabels } from './dispositionTerms';
import { DispositionStatusBadge } from './DispositionsScreen';
import { EvidencePrintPointer, LegalHoldBadge, StatusBadge, useEvidenceLabels } from './EvidenceParts';
import { DispositionRecord } from './EvidencePrints';
import {
  blockerText,
  dispositionItemLabels,
  dispositionKindLabels,
  groundLabels,
  ownerNoticeLabels,
  signOffLabels,
  type OwnerNotice,
  type ReleaseGround,
} from './labels';
import styles from './evidence.module.css';
import { Dd, StandIn } from '../../components/Value';

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function DispositionScreen({ id }: { id: string }) {
  const valid = uuid.test(id);
  const request = useQuery({ ...dispositionQuery(id), enabled: valid, refetchOnWindowFocus: true });
  const { data: settings, error: settingsError } = useAgencySettings();
  if (request.data && settings) return <RequestView request={request.data} settings={settings} />;
  if (!valid || isProblem(request.error, ProblemCodes.notFound)) return <RequestNotFound />;
  if (request.error) return <ProblemMessage error={request.error} action="Could not load the request" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  return <p aria-busy="true">Loading the request…</p>;
}

function RequestNotFound() {
  useEffect(() => {
    document.title = 'Disposition request not found — Authority Records';
  }, []);
  return (
    <>
      <PageHeader
        eyebrow="Evidence"
        title="Disposition request not found"
        meta="There is no request at this address that you can open."
      />
      <OtherAgencyHint />
      <Link to="/evidence/dispositions" search={{}}>
        Back to the requests
      </Link>
    </>
  );
}

function RequestView({ request, settings }: { request: Disposition; settings: AgencySettings }) {
  const user = useCurrentUser();
  const [done, setDone] = useState<string>();
  const doneRef = useRef<HTMLDivElement>(null);
  const when = (utc: string) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);
  const noDecision = whyNoDecision(request, user);
  const setAside = seenItems(request).some(
    (i) => i.outcome?.awaitsWitness && i.blockers.includes('evidence.disposition.not-approved'),
  );
  // One whose approval was set aside cannot be confirmed, nor yet one the rules ask for a sign-off of since: that is said instead.
  const mine = seenItems(request).filter(
    (i) =>
      i.outcome?.awaitsWitness &&
      i.outcome.witnessUserId === user.userId &&
      !i.blockers.includes('evidence.disposition.not-approved'),
  );
  const mayConfirm = mine.some((i) => i.signOffsNeeded.length === 0);
  const lacksSignOff = mine.some((i) => i.signOffsNeeded.length > 0);

  useEffect(() => {
    document.title = `Disposition request ${request.recordNumber} — Authority Records`;
  }, [request.recordNumber]);

  return (
    <>
      <EvidencePrintPointer />
      <PageHeader
        eyebrow="Evidence"
        title={`Disposition request ${request.recordNumber}`}
        meta={
          <span className={styles.headerActions}>
            <DispositionStatusBadge status={request.status} />
            <span>{dispositionKindLabels[request.kind]}</span>
          </span>
        }
        actions={
          <Link className={styles.secondaryLink} to="/evidence/dispositions" search={{}}>
            All requests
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
      {waitsOnLegalHold(request) ? (
        <StatusMessage kind="info" title="This request waits for a custodian of records">
          An item on it is under a legal hold: only its tag and its shelf are shown to you. The other items can be taken
          off the request and asked for on one of their own.
        </StatusMessage>
      ) : (
        request.partNotShown && (
          <StatusMessage kind="info">
            Part of this request is out of your sight: an item, an order, or whom it goes back to. Someone who may see
            all of it decides it and carries it out.
          </StatusMessage>
        )
      )}
      {mine.length > 0 && (
        <StatusMessage kind="info">
          You are named as the witness of a destruction here.{' '}
          {mayConfirm && (
            <>
              Confirm what you saw on <Link to="/evidence/mine">My evidence</Link>.
            </>
          )}
          {mayConfirm && lacksSignOff && ' '}
          {lacksSignOff && 'An item that still needs a sign-off cannot be confirmed until it is recorded.'}
        </StatusMessage>
      )}
      {setAside && (
        <StatusMessage kind="warning" title="A destruction can no longer be confirmed">
          Its approval was set aside after it was recorded, by a hold for example. A custodian sets the destruction
          aside with a correction on the item’s page; then the item is signed off and approved again.
        </StatusMessage>
      )}
      <div className={styles.layout}>
        <div className={styles.column}>
          <Asked request={request} when={when} />
          <Items request={request} when={when} />
          {request.earlierTerms.length > 0 && <EarlierTerms request={request} when={when} />}
        </div>
        <div className={styles.column}>
          <DispositionSteps
            request={request}
            settings={settings}
            onDone={(text) => {
              setDone(text);
              requestAnimationFrame(() => doneRef.current?.focus());
            }}
          />
          {(noDecision || leavesProsecutorToOthers(request, user)) && (
            <section className={styles.card} aria-labelledby="disposition-others-title">
              <h2 id="disposition-others-title" className={styles.cardTitle}>
                For someone else
              </h2>
              {noDecision && <p>{noDecision}</p>}
              {leavesProsecutorToOthers(request, user) && (
                <p>
                  You asked for this, put an item on it, approved it, or recorded or watched a destruction, so another
                  custodian records the prosecutor’s sign-off.
                </p>
              )}
            </section>
          )}
          <DispositionRecord user={user} requestId={request.id} number={request.recordNumber} />
        </div>
      </div>
    </>
  );
}

function Fact({ label, children, wide }: { label: string; children: ReactNode; wide?: boolean }) {
  return (
    <div className={wide ? `${styles.fact} ${styles.factWide}` : styles.fact}>
      <dt>{label}</dt>
      <Dd>{children}</Dd>
    </div>
  );
}

function Asked({ request, when }: { request: Disposition; when: (utc: string) => string }) {
  return (
    <section className={styles.card} aria-labelledby="disposition-asked-title">
      <h2 id="disposition-asked-title" className={styles.cardTitle}>
        What is asked for
      </h2>
      {isOpen(request) && <MergedRecipient request={request} />}
      <dl className={styles.facts}>
        <Fact label="Asked for">{dispositionKindLabels[request.kind]}</Fact>
        <Fact label="By">
          {personText(request.requestedByName)}, {when(request.requestedAtUtc)}
        </Fact>
        <Terms request={request} terms={request.terms} />
        {request.cancelledAtUtc && (
          <Fact label="Cancelled" wide>
            {when(request.cancelledAtUtc)} by {personText(request.cancelledByName)}
            {request.cancelReason && <span className={styles.prewrap}>: {request.cancelReason}</span>}
          </Fact>
        )}
      </dl>
    </section>
  );
}

/** One version of the terms, each field once and only where it was given. */
function Terms({ request, terms: t }: { request: Disposition; terms: DispositionTerms }) {
  const user = useCurrentUser();
  const labels = useEvidenceLabels();
  const methods = useQuery({
    ...picklistQuery(destructionMethods),
    enabled: Boolean(t.destructionMethodCode) && hasPermission(user, Permissions.picklistRead),
  });
  const s = t.state;
  const date = (name: string, day: string | null | undefined) =>
    day && <Fact label={termsLabels[name] ?? name}>{formatDate(day)}</Fact>;
  return (
    <>
      {t.recipientName && (
        <Fact label="Goes back to" wide>
          {t.recipientNameId && hasPermission(user, Permissions.recordsRead) ? (
            <Link to="/names/$nameId" params={{ nameId: t.recipientNameId }} className={styles.targetLink}>
              {t.recipientName}
            </Link>
          ) : (
            t.recipientName
          )}
        </Fact>
      )}
      {t.recipientNotShown && (
        <Fact label="Goes back to" wide>
          <StandIn>Someone who is not shown to you.</StandIn>
        </Fact>
      )}
      {request.kind === 'ReturnToOwner' && !t.recipientName && !t.recipientNotShown && (
        <Fact label="Goes back to" wide>
          Not shown to you.
        </Fact>
      )}
      {t.partyCode && <Fact label="Outside party">{labels.party(t.partyCode)}</Fact>}
      {!t.partyCode && request.wordsWithheld && goesToAParty(request.kind) && (
        <Fact label="Outside party">Not shown to you.</Fact>
      )}
      {t.partyReference && <Fact label="Their reference">{t.partyReference}</Fact>}
      {t.destructionMethodCode && (
        <Fact label="How it is destroyed">{codeLabel(methods.data)(t.destructionMethodCode)}</Fact>
      )}
      {date('reviewOn', t.reviewOn)}
      {t.courtOrderId && (
        <Fact label="Court order" wide>
          An order of the register, which{' '}
          {t.orderDirectsDisposition ? 'itself directs this' : 'only lifts its own hold'}.
        </Fact>
      )}
      {t.orderCourt && (
        <Fact label="Court order" wide>
          {t.orderCourt}, number <span className={styles.mono}>{t.orderNumber}</span>
        </Fact>
      )}
      {t.orderCondition && (
        <Fact label="The order’s condition" wide>
          <span className={styles.prewrap}>{t.orderCondition}</span>
        </Fact>
      )}
      {s?.ground && (
        <Fact label={termsLabels.ground ?? ''} wide>
          {groundLabels[s.ground as ReleaseGround]}
        </Fact>
      )}
      {date('defendantOn', s?.defendantNoticeProvedOn)}
      {date('attorneyOn', s?.attorneyNoticeMailedOn)}
      {date('courtOn', s?.courtNoticeMailedOn)}
      {date('retentionOn', s?.retentionNoticeOn)}
      {s?.ownerNotice && (
        <Fact label={termsLabels.ownerNotice ?? ''}>
          {ownerNoticeLabels[s.ownerNotice as OwnerNotice]}
          {s.ownerNoticeOn && `, ${formatDate(s.ownerNoticeOn)}`}
        </Fact>
      )}
      {s?.fairMarketValue != null && (
        <Fact label="Fair market value">
          {s.fairMarketValue.toLocaleString('en-US', { style: 'currency', currency: 'USD' })}
        </Fact>
      )}
      {date('saleOn', s?.saleNoticeOn)}
      {date('returnNoticeOn', s?.returnNoticeOn)}
      {s?.ownershipContested != null && (
        <Fact label={termsLabels.contested ?? ''}>{s.ownershipContested ? 'Yes' : 'No'}</Fact>
      )}
      {date('requestedOn', s?.returnRequestedOn)}
      {t.reason ? (
        <Fact label="Reason" wide>
          <span className={styles.prewrap}>{t.reason}</span>
        </Fact>
      ) : (
        request.wordsWithheld && (
          <Fact label="Reason" wide>
            <StandIn>
              Withheld: it may say what you may not read. So is anything else typed on the request: a reference, a court
              order, or what the state’s law asks for.
            </StandIn>
          </Fact>
        )
      )}
      {t.relinkReason && (
        <Fact label="Corrected from the name index" wide>
          <span className={styles.prewrap}>{t.relinkReason}</span>
        </Fact>
      )}
    </>
  );
}

function EarlierTerms({ request, when }: { request: Disposition; when: (utc: string) => string }) {
  return (
    <section className={styles.card} aria-labelledby="disposition-earlier-title">
      <h2 id="disposition-earlier-title" className={styles.cardTitle}>
        What was asked for before
      </h2>
      <p className={styles.muted}>Each change set the sign-offs and approvals given until then aside.</p>
      <ol className={styles.chain}>
        {request.earlierTerms.map((t) => (
          <li key={t.version} className={styles.event}>
            <p>
              Version {t.version}, {when(t.recordedAtUtc)} by {personText(t.recordedByName)}
            </p>
            <dl className={styles.facts}>
              <Terms request={request} terms={t} />
            </dl>
          </li>
        ))}
      </ol>
    </section>
  );
}

function Items({ request, when }: { request: Disposition; when: (utc: string) => string }) {
  return (
    <section className={styles.card} aria-labelledby="disposition-items-title">
      <h2 id="disposition-items-title" className={styles.cardTitle}>
        Items <span className={styles.muted}>({request.items.length.toLocaleString()})</span>
      </h2>
      <ul className={styles.chain}>
        {request.items.map((item) =>
          item.tagOnly ? (
            <TagOnlyRow key={item.itemId} item={item} />
          ) : (
            <ItemRow key={item.itemId} item={item} when={when} />
          ),
        )}
      </ul>
    </section>
  );
}

/** An item on the request told by its tag alone: its shelf and that it is under a legal hold, and no step on it. */
function TagOnlyRow({ item: i }: { item: TagOnlyDispositionItem }) {
  return (
    <li className={styles.event}>
      <div className={styles.eventHead}>
        <Link
          to="/evidence/$evidenceId"
          params={{ evidenceId: i.itemId }}
          className={`${styles.tag} ${styles.targetLink}`}
        >
          {i.tagNumber}
        </Link>
        <LegalHoldBadge />
      </div>
      <p>{tagOnlyWhere(i)}</p>
    </li>
  );
}

/** An item on the request: what it still needs in words, who signed and decided, and what became of it. */
function ItemRow({ item: i, when }: { item: DispositionItem; when: (utc: string) => string }) {
  const labels = useEvidenceLabels();
  const open = i.state === 'Open';
  const counts = (stands: boolean) => !stands && <span className={styles.muted}> (no longer counts)</span>;
  return (
    <li className={styles.event}>
      <div className={styles.eventHead}>
        <Link
          to="/evidence/$evidenceId"
          params={{ evidenceId: i.itemId }}
          className={`${styles.tag} ${styles.targetLink}`}
        >
          {i.tagNumber}
        </Link>
        <span>{labels.category(i.categoryCode)}</span>
        {open ? (
          <StatusBadge status={i.status} />
        ) : (
          <span className={`${styles.badge} ${styles.badgeNeutral}`}>{dispositionItemLabels[i.state]}</span>
        )}
      </div>
      {open && i.locationPath && <p>{i.locationPath}</p>}
      {i.outcome && (
        <p>
          {i.outcome.awaitsWitness ? 'Recorded as destroyed' : 'Carried out'} {when(i.outcome.carriedOutAtUtc)} by{' '}
          {personText(i.outcome.carriedOutByName)}
          {i.outcome.awaitsWitness
            ? `; it counts once ${personText(i.outcome.witnessName)} confirms it as witness`
            : i.outcome.witnessConfirmedAtUtc
              ? `, witnessed by ${personText(i.outcome.witnessName)}`
              : ''}
          .
        </p>
      )}
      {!open && !i.outcome && i.endedAtUtc && (
        <p>
          {dispositionItemLabels[i.state]} {when(i.endedAtUtc)} by {personText(i.endedByName)}.
        </p>
      )}
      {open && i.signOffsNeeded.length > 0 && (
        <p>
          Needs the sign-off of{' '}
          {i.signOffsNeeded.map((k) => (k === 'CaseOfficer' ? 'its case officer' : 'the prosecutor')).join(' and ')}.
          {i.isCaseOfficer && i.signOffsNeeded.includes('CaseOfficer') && ' You are its case officer.'}
        </p>
      )}
      {open && i.prosecutorMustAttest && <p>The prosecutor’s document must say that {i.prosecutorMustAttest}.</p>}
      {open &&
        i.blockers.map((code) => (
          <p key={code} className={styles.refusal}>
            {blockerText(code)}
          </p>
        ))}
      {open && i.mayGoOn && <p>The law lets it go on {formatDate(i.mayGoOn)} at the earliest.</p>}
      {i.signOffs.map((s) => (
        <p key={`${s.kind}|${s.recordedAtUtc}`}>
          {signOffLabels[s.kind]} signed off
          {s.kind === 'Prosecutor'
            ? `: ${[s.prosecutorName, s.prosecutorOffice].filter(Boolean).join(', ') || 'name withheld'}${s.signedOn ? `, ${formatDate(s.signedOn)}` : ''}${s.documentReference ? `, document ${s.documentReference}` : ''}. Recorded`
            : ''}{' '}
          {when(s.recordedAtUtc)} by {personText(s.recordedByName)}
          {s.forOfficerWhoLeft && ', in place of an officer who left'}
          {counts(s.stands)}
        </p>
      ))}
      {i.decisions.map((d) => (
        <p key={d.decidedAtUtc}>
          {d.approved ? 'Approved' : 'Denied'} {when(d.decidedAtUtc)} by {personText(d.decidedByName)}
          {/* A denial is a fact of its own: only an approval stops counting. */}
          {d.approved && counts(d.stands)}
          {d.note && <span className={styles.prewrap}>: {d.note}</span>}
        </p>
      ))}
      {i.earlierDenials.map((d) => (
        <p key={d.requestId + d.decidedAtUtc} className={styles.muted}>
          Denied before, on{' '}
          <Link to="/evidence/dispositions/$dispositionId" params={{ dispositionId: d.requestId }}>
            request {d.requestNumber}
          </Link>{' '}
          ({dispositionKindLabels[d.kind].toLowerCase()}), {when(d.decidedAtUtc)}
          {d.note && <span className={styles.prewrap}>: {d.note}</span>}
        </p>
      ))}
    </li>
  );
}
