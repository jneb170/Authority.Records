// One records request (Documents/specs/1.19-records-release.md, "UI": /app/release/{id}): its dates, each with the
// provision it comes from; the Attorney General warning (D8); its steps; the incidents it names with their copies; and
// the pseudonym duties outstanding on them. Requests carry no edit lock: each step is a command the server checks again
// and answers with the request read back. A section of a type the reader cannot read is withheld, never shown empty:
// incidents and copies are null without incident.read, and the pseudonyms are asked for only with records.read too.
import { useEffect, useMemo, useState } from 'react';
import { useMutation, useQueries, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { zodResolver } from '@hookform/resolvers/zod';
import { useForm } from 'react-hook-form';
import { AlertTriangle, ClipboardPen, FilePlus2, Lock, LockOpen, Pencil, UserCheck, UserMinus } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { applyServerErrors, ErrorSummary, Form } from '../../components/form';
import { formatWallDate } from '../../time/wallClock';
import { formatInstant, toLocalInput, utcInstant } from '../../time/zonedTime';
import {
  assignRequest,
  closeRequest,
  correctRequest,
  createCopy,
  incidentPseudonymsQuery,
  recordDuty,
  recordStep,
  releaseKeys,
  releaseRequestQuery,
  reopenRequest,
  startLetter,
  type ReleaseRequest,
} from './api';
import { CopyStatusBadge, FlagBadge, RequestStatusBadge } from './ReleaseBadges';
import { FeesCard } from './FeesCard';
import { LettersCard } from './LettersCard';
import { daysLeftText } from './ReleaseQueueScreen';
import { CloseDialog, DutyDialog, ReasonDialog, RecordStepDialog } from './RequestDialogs';
import { RequestFields } from './RequestFields';
import { copyKindLabel, labelOf, nextDateLabel, receivedVia, requesterKinds, dispositions, dutyLabel } from './labels';
import {
  fieldLabels,
  incidentLabel,
  requestSchema,
  requestValues,
  serverField,
  toUpdateBody,
  type RequestFormValues,
} from './requestForm';
import styles from './release.module.css';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';
import { Dd } from '../../components/Value';

type Dialog =
  | { kind: 'step' }
  | { kind: 'close' }
  | { kind: 'reopen' }
  | {
      kind: 'duty';
      pseudonymId: string;
      pseudonym: string;
      outstanding: string[];
      version: string;
      incidentId: string;
    };

export function ReleaseRequestScreen({ id }: { id: string }) {
  const settings = useAgencySettings();
  const { data: request, error } = useQuery(releaseRequestQuery(id));
  useEffect(() => {
    document.title = `${request?.number ?? 'Records request'} — Authority Records`;
  }, [request?.number]);
  if (error)
    return (
      <>
        <ProblemMessage error={error} action="Could not load the request" />
        {error instanceof ApiProblem && error.code === ProblemCodes.notFound && <OtherAgencyHint />}
      </>
    );
  if (settings.error) return <ProblemMessage error={settings.error} action="Could not load the agency's settings" />;
  if (!request || !settings.data) return <p role="status">Loading…</p>;
  return <RequestView request={request} timeZone={settings.data.timeZoneId} clock={settings.data.timeDisplayFormat} />;
}

function RequestView({ request, timeZone, clock }: { request: ReleaseRequest; timeZone: string; clock: string }) {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const user = useCurrentUser();
  const canWrite = hasPermission(user, Permissions.releaseWrite);
  const canPrepare = hasPermission(user, Permissions.releasePrepare) && hasPermission(user, Permissions.incidentRead);
  const readsPeople = hasPermission(user, Permissions.recordsRead) && hasPermission(user, Permissions.incidentRead);
  const canRecordDuty = readsPeople && hasPermission(user, Permissions.recordsPseudonym);
  const closed = request.status === 'Closed';
  const [dialog, setDialog] = useState<Dialog>();
  const [editing, setEditing] = useState(false);
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  const [notice, setNotice] = useState<string>();
  // The agency's today when the page opened, the dialogs' default date.
  const [today] = useState(() => toLocalInput(Date.now(), timeZone).slice(0, 10));

  /** A change answers the request read back: it replaces the one on screen, and the queue is read again. */
  const changed = async (next: unknown) => {
    if (next && typeof next === 'object' && 'id' in next)
      queryClient.setQueryData(releaseKeys.request(request.id), next as ReleaseRequest);
    else await queryClient.invalidateQueries({ queryKey: releaseKeys.request(request.id) });
    await queryClient.invalidateQueries({ queryKey: ['release', 'list'] });
  };

  /**
   * A refusal because someone saved the request meanwhile (409 `concurrency`): the request is read again, so the next
   * step starts from its newest version. The refusal itself is shown where the step was taken.
   */
  const rereadOnConflict = async (e: unknown) => {
    if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency)
      await queryClient.invalidateQueries({ queryKey: releaseKeys.request(request.id) });
  };
  /** Sends a step and, when it is refused as stale, reads the request again before the dialog shows the refusal. */
  const sending =
    <T,>(send: (body: T) => Promise<void>) =>
    async (body: T) => {
      try {
        await send(body);
      } catch (e) {
        await rereadOnConflict(e);
        throw e;
      }
    };

  const assign = useMutation({
    mutationFn: (userId: string | null) => assignRequest(request.id, { userId, expectedVersion: request.version }),
    onMutate: () => setProblem(undefined),
    onSuccess: async (next, userId) => {
      await changed(next);
      setNotice(userId ? 'The request is assigned to you.' : 'The request is no longer assigned to anyone.');
    },
    onError: async (e) => {
      setProblem({ error: e, action: 'Could not change the assignment' });
      await rereadOnConflict(e);
    },
  });

  const prepare = useMutation({
    mutationFn: (v: { incidentId: string; kind: 'BasicInformation' | 'Report'; fromCopyId?: string }) =>
      createCopy(request.id, v),
    onMutate: () => setProblem(undefined),
    onSuccess: async (created) => {
      await queryClient.invalidateQueries({ queryKey: releaseKeys.request(request.id) });
      await navigate({ to: '/release/copies/$copyId', params: { copyId: created.id } });
    },
    onError: (e) => setProblem({ error: e, action: 'Could not start the copy' }),
  });

  const write = useMutation({
    mutationFn: (kind: string) => startLetter(request.id, kind),
    onMutate: () => setProblem(undefined),
    onSuccess: async (created) => {
      await queryClient.invalidateQueries({ queryKey: releaseKeys.request(request.id) });
      await navigate({
        to: '/release/$requestId/letters/$letterId',
        params: { requestId: request.id, letterId: created.id },
      });
    },
    onError: (e) => setProblem({ error: e, action: 'Could not start the letter' }),
  });

  const assignedToMe = request.assignedToUserId === user.userId;
  const ruling = request.rulingNeeded;
  const d = request.dates;

  return (
    <>
      <PageHeader
        eyebrow="Records request"
        title={<span className={styles.mono}>{request.number}</span>}
        meta={
          <span className={styles.badges}>
            <RequestStatusBadge status={request.status} label={request.statusLabel} />
            <FlagBadge flag={d.flag} />
            <span>
              Received {formatWallDate(request.receivedOn)} by {labelOf(receivedVia, request.receivedVia).toLowerCase()}
              {request.assignedToUserId
                ? `, assigned to ${assignedToMe ? 'you' : (request.assignedToName ?? 'a user with no name set')}`
                : ', not assigned'}
            </span>
          </span>
        }
        actions={
          canWrite &&
          !editing && (
            <>
              {/* A closed request takes a note only; assigning and correcting wait until it is reopened. */}
              <Button onPress={() => setDialog({ kind: 'step' })}>
                <ClipboardPen aria-hidden="true" />
                {closed ? 'Add a note' : 'Record a step'}
              </Button>
              {!closed &&
                (assignedToMe ? (
                  <Button onPress={() => assign.mutate(null)} isPending={assign.isPending}>
                    <UserMinus aria-hidden="true" />
                    Unassign
                  </Button>
                ) : (
                  <Button onPress={() => assign.mutate(user.userId)} isPending={assign.isPending}>
                    <UserCheck aria-hidden="true" />
                    Assign to me
                  </Button>
                ))}
              {!closed && (
                <Button onPress={() => setEditing(true)}>
                  <Pencil aria-hidden="true" />
                  Correct details
                </Button>
              )}
              {closed ? (
                <Button variant="primary" onPress={() => setDialog({ kind: 'reopen' })}>
                  <LockOpen aria-hidden="true" />
                  Reopen
                </Button>
              ) : (
                <Button variant="primary" onPress={() => setDialog({ kind: 'close' })}>
                  <Lock aria-hidden="true" />
                  Close
                </Button>
              )}
            </>
          )
        }
      />
      <div className={styles.stack}>
        {notice && (
          <StatusMessage kind="success" dismissible onDismiss={() => setNotice(undefined)}>
            {notice}
          </StatusMessage>
        )}
        {problem && (
          <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
        )}
        {ruling && (
          <StatusMessage kind="warning" title="An Attorney General decision is needed">
            {ruling} Record the ruling request, or a previous determination, as a step.
          </StatusMessage>
        )}
        {request.rulingRequestedLate && (
          <StatusMessage kind="warning" title="The ruling was requested late">
            It was asked for after the law&apos;s last day, so the information withheld is presumed public.
          </StatusMessage>
        )}

        {editing ? (
          <CorrectionForm
            request={request}
            timeZone={timeZone}
            canPickIncidents={hasPermission(user, Permissions.incidentRead)}
            onConflict={rereadOnConflict}
            onDone={async (next) => {
              if (next) {
                await changed(next);
                setNotice('The details are corrected.');
              }
              setEditing(false);
            }}
          />
        ) : (
          <>
            <DatesCard request={request} />
            <section className={styles.card} aria-labelledby="release-requester">
              <h2 id="release-requester" className={styles.cardTitle}>
                Requester and request
              </h2>
              <dl className={styles.facts}>
                <Fact term="Requester" value={request.requesterName} />
                {request.requesterOrganization && <Fact term="Organization" value={request.requesterOrganization} />}
                <Fact term="Kind" value={labelOf(requesterKinds, request.requesterKind)} />
                {request.requesterContact && <Fact term="Contact" value={request.requesterContact} />}
                <Fact term="Received" value={formatInstant(utcInstant(request.receivedAtUtc), timeZone, clock)} />
                {request.postmarkedOn && <Fact term="Postmarked" value={formatWallDate(request.postmarkedOn)} />}
              </dl>
              <h3 className={styles.subTitle}>What was asked for</h3>
              <p className={styles.entryNote}>{request.description}</p>
              <p className={styles.note}>
                The requester&apos;s details are never printed on a copy (it prints the request number) and the audit
                trail leaves them out.
              </p>
              {closed && (
                <>
                  <h3 className={styles.subTitle}>Closed</h3>
                  <dl className={styles.facts}>
                    <Fact term="Disposition" value={labelOf(dispositions, request.disposition)} />
                    {request.closedAtUtc && (
                      <Fact term="Closed at" value={formatInstant(utcInstant(request.closedAtUtc), timeZone, clock)} />
                    )}
                  </dl>
                  {request.closingSummary && <p className={styles.entryNote}>{request.closingSummary}</p>}
                </>
              )}
            </section>
          </>
        )}

        {/* Without incident.read the request's incidents and copies are withheld (null), never shown as none. */}
        {request.incidents && (
          <IncidentsCard
            request={request}
            timeZone={timeZone}
            clock={clock}
            canPrepare={canPrepare && !closed}
            preparing={prepare.isPending ? prepare.variables : undefined}
            onPrepare={(v) => prepare.mutate(v)}
          />
        )}
        {request.incidents && readsPeople && request.incidents.length > 0 && (
          <PseudonymDuties
            incidents={request.incidents.map((i) => ({ id: i.id, label: incidentLabel(i) }))}
            canRecord={canRecordDuty}
            onRecord={(p) => setDialog({ kind: 'duty', ...p })}
          />
        )}
        <LettersCard
          request={request}
          timeZone={timeZone}
          clock={clock}
          canWrite={canWrite && !closed && !editing}
          starting={write.isPending}
          onStart={(kind) => write.mutate(kind)}
        />
        {request.fees && (
          <FeesCard
            request={request}
            cost={request.fees}
            today={today}
            timeZone={timeZone}
            canWrite={canWrite && !editing}
            canIssue={hasPermission(user, Permissions.releaseIssue) && !editing}
            sending={sending}
            onChanged={async (next, said) => {
              await changed(next);
              setNotice(said || undefined);
            }}
          />
        )}
        <EntriesCard request={request} timeZone={timeZone} clock={clock} />
      </div>

      {dialog?.kind === 'step' && (
        <RecordStepDialog
          request={request}
          closed={closed}
          today={today}
          onSend={sending(async (body) => {
            const next = await recordStep(request.id, body);
            await changed(next);
            setNotice('The step is recorded.');
          })}
          onClose={() => setDialog(undefined)}
        />
      )}
      {dialog?.kind === 'close' && (
        <CloseDialog
          request={request}
          onSend={sending(async (body) => {
            await changed(await closeRequest(request.id, body));
            setNotice('The request is closed.');
          })}
          onClose={() => setDialog(undefined)}
        />
      )}
      {dialog?.kind === 'reopen' && (
        <ReasonDialog
          title="Reopen the request"
          label="Why it is reopened"
          submitLabel="Reopen the request"
          version={request.version}
          onSend={sending(async (body) => {
            await changed(await reopenRequest(request.id, body));
            setNotice('The request is open again.');
          })}
          onClose={() => setDialog(undefined)}
        />
      )}
      {dialog?.kind === 'duty' && (
        <DutyDialog
          pseudonym={dialog.pseudonym}
          outstanding={dialog.outstanding}
          version={dialog.version}
          today={today}
          onSend={async (body) => {
            try {
              await recordDuty(dialog.pseudonymId, body);
            } catch (e) {
              // A pseudonym changed meanwhile: its newest version is read, for the next try.
              if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency)
                await queryClient.invalidateQueries({ queryKey: releaseKeys.pseudonyms(dialog.incidentId) });
              throw e;
            }
            await queryClient.invalidateQueries({ queryKey: releaseKeys.pseudonyms(dialog.incidentId) });
            setNotice('The duty is recorded.');
          }}
          onClose={() => setDialog(undefined)}
        />
      )}
    </>
  );
}

function Fact({ term, value }: { term: string; value: React.ReactNode }) {
  return (
    <div className={styles.fact}>
      <dt>{term}</dt>
      <Dd>{value}</Dd>
    </div>
  );
}

/** A date with the provision it comes from, where the state's law sets one. */
function Dated({ date, citation }: { date: string; citation?: string | null }) {
  return (
    <>
      {formatWallDate(date)}
      {citation && <span className={styles.citation}>{citation}</span>}
    </>
  );
}

function DatesCard({ request }: { request: ReleaseRequest }) {
  const d = request.dates;
  return (
    <section className={styles.card} aria-labelledby="release-dates">
      <h2 id="release-dates" className={styles.cardTitle}>
        Dates
      </h2>
      {d.nextDate ? (
        <p className={styles.actions}>
          <strong>
            {nextDateLabel(d.nextDateKind)}: {formatWallDate(d.nextDate)}
          </strong>
          <span>{daysLeftText(d.businessDaysLeft)}</span>
          <FlagBadge flag={d.flag} />
        </p>
      ) : (
        <p className={styles.note}>Nothing is due now.</p>
      )}
      <dl className={styles.facts}>
        {d.dueOn && <Fact term="Due" value={<Dated date={d.dueOn} citation="The earliest of the dates below" />} />}
        {d.statutoryDueOn && (
          <Fact
            term={request.lawName ? 'Last day to ask for a ruling' : "The law's date"}
            value={<Dated date={d.statutoryDueOn} citation={d.statutoryCitation} />}
          />
        )}
        {d.originalStatutoryDueOn && (
          <Fact
            term="Before the clock restarted"
            value={<Dated date={d.originalStatutoryDueOn} citation={d.statutoryCitation} />}
          />
        )}
        {d.productionDueOn && (
          <Fact
            term="Produce, or say when, by"
            value={<Dated date={d.productionDueOn} citation={d.productionCitation} />}
          />
        )}
        {d.targetDueOn && <Fact term="Agency's target" value={<Dated date={d.targetDueOn} />} />}
        {d.dueOnSetByHand && <Fact term="Set by hand" value={<Dated date={d.dueOnSetByHand} />} />}
        {d.rulingSubmissionDueOn && (
          <Fact
            term="Send the information for the ruling by"
            value={<Dated date={d.rulingSubmissionDueOn} citation={d.rulingSubmissionCitation} />}
          />
        )}
        {d.productionPromisedOn && (
          <Fact term="Promised to the requester" value={<Dated date={d.productionPromisedOn} />} />
        )}
        {d.clarificationSentOn && (
          <Fact
            term="Clarification asked for"
            value={<Dated date={d.clarificationSentOn} citation={d.clarificationMethod ?? undefined} />}
          />
        )}
        {d.clarificationWithdrawalOn && (
          <Fact term="Withdrawn if no answer by" value={<Dated date={d.clarificationWithdrawalOn} />} />
        )}
        <Fact term="Deadlines count from" value={<Dated date={d.clockStartsOn} />} />
      </dl>
      <p className={styles.note}>
        Worked out on the agency&apos;s business-day calendar. A calendar change can bring a date forward, never move it
        later.
      </p>
    </section>
  );
}

function IncidentsCard({
  request,
  timeZone,
  clock,
  canPrepare,
  preparing,
  onPrepare,
}: {
  request: ReleaseRequest;
  timeZone: string;
  clock: string;
  canPrepare: boolean;
  preparing: { incidentId: string; kind: string; fromCopyId?: string } | undefined;
  onPrepare: (v: { incidentId: string; kind: 'BasicInformation' | 'Report'; fromCopyId?: string }) => void;
}) {
  const incidents = request.incidents ?? [];
  const copies = request.copies ?? [];
  // Copies of an incident the request no longer names (a correction took it off): still the request's, and an issued
  // one is the record of what left, so they stay listed.
  const named = new Set(incidents.map((i) => i.id));
  const others = copies.filter((c) => !named.has(c.incidentId));
  return (
    <section className={styles.card} aria-labelledby="release-incidents">
      <h2 id="release-incidents" className={styles.cardTitle}>
        Incidents and release copies
      </h2>
      {incidents.length === 0 ? (
        <p className={styles.note}>
          The request names no incident you can see. Correct its details to name one before preparing a copy.
        </p>
      ) : (
        <ul className={styles.list}>
          {incidents.map((incident) => {
            const label = incidentLabel(incident);
            const own = copies.filter((c) => c.incidentId === incident.id);
            const issued = own.filter((c) => c.status === 'Issued');
            const busy = preparing?.incidentId === incident.id;
            return (
              <li key={incident.id}>
                <h3 className={styles.subTitle}>
                  <Link to="/incidents/$incidentId" params={{ incidentId: incident.id }}>
                    {label}
                  </Link>
                </h3>
                {own.length === 0 ? (
                  <p className={styles.note}>No copy yet.</p>
                ) : (
                  <ul className={styles.list} aria-label={`Copies of ${label}`}>
                    {own.map((c) => (
                      <li key={c.id} className={styles.copyRow}>
                        <span>
                          <Link to="/release/copies/$copyId" params={{ copyId: c.id }}>
                            Copy {c.sequence}: {copyKindLabel(c.kind)}
                          </Link>{' '}
                          <span className={styles.muted}>
                            {c.issuedAtUtc
                              ? `issued ${formatInstant(utcInstant(c.issuedAtUtc), timeZone, clock)}`
                              : `started ${formatInstant(utcInstant(c.createdAtUtc), timeZone, clock)}`}
                          </span>
                        </span>
                        <CopyStatusBadge status={c.status} />
                      </li>
                    ))}
                  </ul>
                )}
                {canPrepare && (
                  <div className={styles.actions}>
                    <Button
                      onPress={() => onPrepare({ incidentId: incident.id, kind: 'BasicInformation' })}
                      isPending={busy && preparing?.kind === 'BasicInformation' && !preparing.fromCopyId}
                      isDisabled={Boolean(preparing)}
                    >
                      <FilePlus2 aria-hidden="true" />
                      Prepare basic information
                    </Button>
                    <Button
                      onPress={() => onPrepare({ incidentId: incident.id, kind: 'Report' })}
                      isPending={busy && preparing?.kind === 'Report' && !preparing.fromCopyId}
                      isDisabled={Boolean(preparing)}
                    >
                      <FilePlus2 aria-hidden="true" />
                      Prepare a release copy
                    </Button>
                    {issued.map((c) => (
                      <Button
                        key={c.id}
                        variant="quiet"
                        onPress={() =>
                          onPrepare({
                            incidentId: incident.id,
                            kind: c.kind as 'BasicInformation' | 'Report',
                            fromCopyId: c.id,
                          })
                        }
                        isPending={preparing?.fromCopyId === c.id}
                        isDisabled={Boolean(preparing)}
                      >
                        Start from copy {c.sequence}
                      </Button>
                    ))}
                  </div>
                )}
              </li>
            );
          })}
        </ul>
      )}
      {others.length > 0 && (
        <>
          <h3 className={styles.subTitle}>Copies of incidents the request no longer names</h3>
          <ul className={styles.list} aria-label="Copies of incidents the request no longer names">
            {others.map((c) => (
              <li key={c.id} className={styles.copyRow}>
                <span>
                  <Link to="/release/copies/$copyId" params={{ copyId: c.id }}>
                    Copy {c.sequence}: {copyKindLabel(c.kind)}
                  </Link>{' '}
                  <span className={styles.muted}>
                    of incident record {c.recordNumber},{' '}
                    {c.issuedAtUtc
                      ? `issued ${formatInstant(utcInstant(c.issuedAtUtc), timeZone, clock)}`
                      : `started ${formatInstant(utcInstant(c.createdAtUtc), timeZone, clock)}`}
                  </span>
                </span>
                <CopyStatusBadge status={c.status} />
              </li>
            ))}
          </ul>
        </>
      )}
    </section>
  );
}

/**
 * The duties a pseudonym's basis brings with no entry yet (D13), for every incident the request names: the request page
 * lists any outstanding, so the clerk sees them before anything leaves. Read with records.read and incident.read.
 */
function PseudonymDuties({
  incidents,
  canRecord,
  onRecord,
}: {
  incidents: { id: string; label: string }[];
  canRecord: boolean;
  onRecord: (p: {
    pseudonymId: string;
    pseudonym: string;
    outstanding: string[];
    version: string;
    incidentId: string;
  }) => void;
}) {
  const results = useQueries({ queries: incidents.map((i) => incidentPseudonymsQuery(i.id)) });
  const rows = incidents.flatMap((incident, i) =>
    (results[i]?.data ?? []).filter((p) => p.outstandingDuties.length > 0).map((p) => ({ incident, p })),
  );
  const failed = results.find((r) => r.error)?.error;
  if (rows.length === 0 && !failed) return null;
  return (
    <section className={styles.card} aria-labelledby="release-duties">
      <h2 id="release-duties" className={styles.cardTitle}>
        <AlertTriangle aria-hidden="true" className={styles.titleIcon} />
        Pseudonym duties outstanding
      </h2>
      {failed !== undefined && <ProblemMessage error={failed} action="Could not read the pseudonyms" />}
      <ul className={styles.list}>
        {rows.map(({ incident, p }) => (
          <li key={p.id} className={styles.copyRow}>
            <span>
              <strong>{p.pseudonym}</strong> on {incident.label} ({p.basisLabel}):{' '}
              {p.outstandingDuties.map(dutyLabel).join('; ')}
            </span>
            {canRecord && (
              <Button
                onPress={() =>
                  onRecord({
                    pseudonymId: p.id,
                    pseudonym: p.pseudonym,
                    outstanding: p.outstandingDuties,
                    version: p.version,
                    incidentId: incident.id,
                  })
                }
              >
                Record a duty
              </Button>
            )}
          </li>
        ))}
      </ul>
    </section>
  );
}

function EntriesCard({ request, timeZone, clock }: { request: ReleaseRequest; timeZone: string; clock: string }) {
  return (
    <section className={styles.card} aria-labelledby="release-entries">
      <h2 id="release-entries" className={styles.cardTitle}>
        Steps
      </h2>
      {request.entries.length === 0 ? (
        <p className={styles.note}>No step recorded yet.</p>
      ) : (
        <ol className={styles.entries}>
          {request.entries.map((e, i) => (
            <li key={`${e.atUtc}-${i}`}>
              <span>
                {e.onDate ? formatWallDate(e.onDate) : formatInstant(utcInstant(e.atUtc), timeZone, clock)}
                <span className={styles.citation}>{e.byName ?? 'A user with no name set'}</span>
              </span>
              <span>
                <strong>{e.label}</strong>
                {e.note && <p className={styles.entryNote}>{e.note}</p>}
              </span>
            </li>
          ))}
        </ol>
      )}
    </section>
  );
}

const correctionId = 'correct-request';

function CorrectionForm({
  request,
  timeZone,
  canPickIncidents,
  onConflict,
  onDone,
}: {
  request: ReleaseRequest;
  timeZone: string;
  canPickIncidents: boolean;
  /** A refusal as stale: the request is read again (the form keeps what was typed). */
  onConflict: (e: unknown) => Promise<void>;
  onDone: (next: ReleaseRequest | undefined) => Promise<void>;
}) {
  const schema = useMemo(() => requestSchema(timeZone), [timeZone]);
  // The version the correction began with: a later read never makes it stale.
  const [version] = useState(request.version);
  const form = useForm<RequestFormValues>({
    resolver: zodResolver(schema),
    defaultValues: requestValues(request, timeZone),
    shouldFocusError: false,
  });
  // Typed input counts as unsaved (classic B0, D17), with no prompt on leaving: the correction never had one.
  useReportUnsaved(form.formState.isDirty);
  const [problem, setProblem] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const submit = form.handleSubmit(async (values) => {
    setProblem(undefined);
    setUnplaced([]);
    try {
      const next = await correctRequest(request.id, toUpdateBody(values, timeZone, version, request));
      await onDone(next && typeof next === 'object' && 'id' in next ? (next as ReleaseRequest) : undefined);
    } catch (e) {
      const { handled, unplaced: rest } = applyServerErrors(e, form, serverField);
      if (handled) setUnplaced(rest);
      else setProblem(e);
      await onConflict(e);
    }
  });
  return (
    <Form id={correctionId} label="Correct the request's details" onSubmit={(e) => void submit(e)}>
      <div className={styles.stack}>
        <StatusMessage kind="info" title="Correcting the details">
          A corrected postmark, or received date for a request without one, works the dates out again. A new channel or
          time of day on the same date moves nothing.
        </StatusMessage>
        <ErrorSummary
          formId={correctionId}
          errors={form.formState.errors}
          labels={fieldLabels}
          other={unplaced}
          submitCount={form.formState.submitCount}
        />
        {problem !== undefined && <ProblemMessage error={problem} action="Could not correct the details" />}
        <RequestFields
          formId={correctionId}
          control={form.control}
          timeZone={timeZone}
          canPickIncidents={canPickIncidents}
        />
        <div className={styles.formActions}>
          <Button type="submit" variant="primary" isPending={form.formState.isSubmitting}>
            Save the correction
          </Button>
          <Button variant="quiet" onPress={() => void onDone(undefined)}>
            Cancel
          </Button>
        </div>
      </div>
    </Form>
  );
}
