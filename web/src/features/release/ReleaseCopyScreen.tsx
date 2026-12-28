// The workbench of a release copy (Documents/specs/1.19-records-release.md, "UI": /app/release/copies/{id}; D10 to D21).
// Every item that could go out is listed by section, and nothing goes out unless the clerk includes it; what the law
// protects is locked with its reason; a report concerning a juvenile offender is refused outright. Values come from the
// server read with the reader's permissions: an item the law withholds, or one the reader cannot read, has none, and
// the screen says so rather than show anything. A second person issues the copy (the agency's separation setting, the
// server's to enforce); the issued PDF is stored as issued and downloads byte for byte. Each decision is saved as it is
// made, with the version it began from, and answers with the workbench read back.
import { useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { ArchiveX, FileCheck2, Gavel } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DownloadPdfButton } from '../../components/DownloadButtons';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { formatInstant, formatInstantDate, toLocalInput, utcInstant } from '../../time/zonedTime';
import { recordsCheckMark } from '../incidents/review/recordsCheckApi';
import {
  copyFile,
  decideCopy,
  discardCopy,
  issueCopy,
  recordPseudonym,
  releaseCopyQuery,
  releaseKeys,
  type IssuedReleaseCopy,
  type ReleaseCopy,
  type ReleaseCopyElement,
  type ReleaseDecision,
  type ReleaseSpanInput,
} from './api';
import { CopyElementRow, involvementOf, protectionNotRecorded, type ElementActions } from './CopyElementRow';
import { isDecided } from './copyText';
import { CopyPreview } from './CopyPreview';
import { PseudonymDialog } from './PseudonymDialog';
import { CopyStatusBadge } from './ReleaseBadges';
import { ReasonDialog } from './RequestDialogs';
import { copyKindLabel } from './labels';
import styles from './release.module.css';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';
import { Dd } from '../../components/Value';

export function ReleaseCopyScreen({ id }: { id: string }) {
  const settings = useAgencySettings();
  const { data: copy, error } = useQuery(releaseCopyQuery(id));
  useEffect(() => {
    document.title = `${copy ? `${copy.requestNumber}-${copy.sequence}` : 'Release copy'} — Authority Records`;
  }, [copy]);
  if (error)
    return (
      <>
        <ProblemMessage error={error} action="Could not load the copy" />
        {error instanceof ApiProblem && error.code === ProblemCodes.notFound && <OtherAgencyHint />}
      </>
    );
  if (settings.error) return <ProblemMessage error={settings.error} action="Could not load the agency's settings" />;
  if (!copy || !settings.data) return <p role="status">Loading…</p>;
  return <Workbench copy={copy} timeZone={settings.data.timeZoneId} clock={settings.data.timeDisplayFormat} />;
}

function Workbench({ copy, timeZone, clock }: { copy: ReleaseCopy; timeZone: string; clock: string }) {
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  const draft = copy.status === 'Draft';
  const canPrepare = hasPermission(user, Permissions.releasePrepare);
  const canIssue = hasPermission(user, Permissions.releaseIssue);
  const canPseudonym =
    hasPermission(user, Permissions.recordsPseudonym) && hasPermission(user, Permissions.recordsRead);
  const canDecide = canPrepare && draft && !copy.refusal;
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  const [notice, setNotice] = useState<string>();
  const [confirmIssue, setConfirmIssue] = useState(false);
  const [discarding, setDiscarding] = useState(false);
  const [issued, setIssued] = useState<IssuedReleaseCopy>();
  const [pseudonymFor, setPseudonymFor] = useState<{ involvementId: string; label: string }>();
  // The agency's today when the page opened, the dialogs' default date.
  const [today] = useState(() => toLocalInput(Date.now(), timeZone).slice(0, 10));

  const replace = async (next: unknown) => {
    if (next && typeof next === 'object' && 'sections' in next)
      queryClient.setQueryData(releaseKeys.copy(copy.id), next as ReleaseCopy);
    else await queryClient.invalidateQueries({ queryKey: releaseKeys.copy(copy.id) });
    await queryClient.invalidateQueries({ queryKey: releaseKeys.request(copy.requestId) });
  };

  const decide = useMutation({
    mutationFn: (body: { decisions: ReleaseDecision[]; confirmations?: { kind: 'Age' | 'Location'; key: string }[] }) =>
      decideCopy(copy.id, { ...body, expectedVersion: copy.version }),
    onMutate: () => {
      setProblem(undefined);
      setNotice(undefined);
    },
    onSuccess: async (next, body) => {
      await replace(next);
      setNotice(body.confirmations?.length ? 'Confirmation recorded.' : 'Decision saved.');
    },
    onError: async (e) => {
      setProblem({ error: e, action: 'Could not save the decision' });
      // Someone saved the copy meanwhile: read it again, so the next decision starts from what is there now.
      if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency)
        await queryClient.invalidateQueries({ queryKey: releaseKeys.copy(copy.id) });
    },
  });

  const issue = useMutation({
    mutationFn: () => issueCopy(copy.id, copy.version),
    onMutate: () => {
      setProblem(undefined);
      setNotice(undefined);
    },
    onSuccess: async (result) => {
      setIssued(result);
      await replace(undefined);
      await queryClient.invalidateQueries({ queryKey: ['release', 'list'] });
    },
    onError: async (e) => {
      setProblem({ error: e, action: 'Could not issue the copy' });
      // Someone saved the copy meanwhile: read it again, so the next attempt starts from what is there now.
      if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency)
        await queryClient.invalidateQueries({ queryKey: releaseKeys.copy(copy.id) });
    },
  });

  /** Saves decisions, answering whether the server took them (its refusal is shown by the mutation). */
  const save = async (body: Parameters<typeof decide.mutateAsync>[0]) => {
    try {
      await decide.mutateAsync(body);
      return true;
    } catch {
      return false;
    }
  };

  const actions: ElementActions = {
    include: (e: ReleaseCopyElement, spans?: ReleaseSpanInput[], reviewed?: boolean, note?: string) =>
      save({
        decisions: [
          {
            key: e.key,
            decision: 'Included',
            reasonCode: null,
            note: note ?? null,
            reviewed: e.isFreeText ? Boolean(reviewed) : false,
            spans: e.isFreeText ? (spans ?? []) : null,
          },
        ],
      }),
    withhold: (e: ReleaseCopyElement, reasonCode: string, note: string | undefined) =>
      save({
        decisions: [{ key: e.key, decision: 'Withheld', reasonCode, note: note ?? null, reviewed: false, spans: null }],
      }),
    confirm: (kind, key) => decide.mutate({ decisions: [], confirmations: [{ kind, key }] }),
    // The server withholds a protected element under the protection's own reason whatever is sent (ReleaseCopy.Decide).
    recordProtected: (e: ReleaseCopyElement) =>
      save({
        decisions: [
          {
            key: e.key,
            decision: 'Withheld',
            reasonCode: copy.protectedReasonCode,
            note: null,
            reviewed: false,
            spans: null,
          },
        ],
      }),
    recordPseudonym: (involvementId, label) => setPseudonymFor({ involvementId, label }),
  };

  const preparedByText = copy.preparedBy.length > 0 ? copy.preparedBy.join(', ') : 'nobody yet';
  // While the copy is being prepared only: an issued or discarded copy is no longer anybody's work.
  const recordsMark = draft
    ? recordsCheckMark(
        copy.recordsCheckState,
        copy.recordsSentBackAtUtc ? formatInstantDate(utcInstant(copy.recordsSentBackAtUtc), timeZone) : undefined,
      )
    : undefined;
  // People on the report as suspects (their role element, "person.{id}.role"): no pseudonym is offered for them.
  const suspects = new Set(
    copy.sections
      .flatMap((s) => s.elements)
      .filter((e) => e.value === 'Suspect')
      .map((e) => /^person\.([0-9a-f-]{36})\.role$/i.exec(e.key)?.[1])
      .filter((id): id is string => Boolean(id)),
  );

  return (
    <>
      <PageHeader
        eyebrow={`Release copy · ${copyKindLabel(copy.kind)}`}
        title={
          <>
            Copy {copy.sequence} of <span className={styles.mono}>{copy.requestNumber}</span>
          </>
        }
        meta={
          <span className={styles.badges}>
            <CopyStatusBadge status={copy.status} />
            <span>
              Incident{' '}
              <Link to="/incidents/$incidentId" params={{ incidentId: copy.incidentId }}>
                {copy.incidentNumber || copy.recordNumber}
              </Link>
              {' · '}
              <Link to="/release/$requestId" params={{ requestId: copy.requestId }}>
                Back to the request
              </Link>
            </span>
            {/* Records' check after approval (post-MVP item 14): a plain mark for the preparer. The copy never carries
                it, and issuing does not wait for it. */}
            {recordsMark && <span>{recordsMark}</span>}
          </span>
        }
        actions={
          canPrepare &&
          draft && (
            <Button onPress={() => setDiscarding(true)}>
              <ArchiveX aria-hidden="true" />
              Discard…
            </Button>
          )
        }
      />
      <div className={styles.stack}>
        <p className={styles.copyBanner}>
          <strong>This is the workbench, not the copy.</strong> Free text is shown as the record holds it: what the copy
          withholds is struck through and outlined, with what the copy prints in its place in brackets after it. Items
          withheld by law show no value here. The issued PDF, stored as issued, is the record of what left.
        </p>
        {notice && (
          <StatusMessage kind="success" dismissible onDismiss={() => setNotice(undefined)}>
            {notice}
          </StatusMessage>
        )}
        {problem && (
          <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
        )}
        {copy.refusal && (
          <section className={styles.refusal} aria-labelledby="release-refusal">
            <h2 id="release-refusal">This report cannot be released</h2>
            {copy.refusal === 'release.juvenile' ? (
              <p>
                It concerns a juvenile in an offender role, arrested or cited. A law enforcement record concerning a
                child is not disclosed to the public, so no copy of it can be prepared or issued, whatever anyone
                decides here. Discard this copy and answer the request without it.
              </p>
            ) : (
              <p>{copy.refusalText} No copy of it can be prepared or issued, whatever anyone decides here.</p>
            )}
          </section>
        )}
        {copy.warnings.map((w) => (
          <StatusMessage key={w} kind="warning">
            {w}
          </StatusMessage>
        ))}

        {copy.status === 'Issued' && (
          <StatusMessage kind="info" title="What left is the issued file">
            The items below show the record as it stands today, not as it was issued. The stored PDF, downloaded above,
            is exactly what left.
          </StatusMessage>
        )}
        <IssuePanel
          copy={copy}
          canIssue={canIssue}
          issued={issued}
          preparedByText={preparedByText}
          timeZone={timeZone}
          clock={clock}
          isIssuing={issue.isPending}
          onIssue={() => setConfirmIssue(true)}
        />

        {copy.requiredConfirmations.length > 0 && (
          <section className={styles.card} aria-labelledby="release-ages">
            <h2 id="release-ages" className={styles.cardTitle}>
              Ages to confirm
            </h2>
            <p className={styles.note}>
              The record cannot settle these people&apos;s ages at the time. The copy cannot be issued until each is
              confirmed as not under the age.
            </p>
            <ul className={styles.list}>
              {copy.requiredConfirmations.map((c) => (
                <li key={c.key} className={styles.copyRow}>
                  <span>{c.label}</span>
                  {c.confirmed ? (
                    <span className={`${styles.badge} ${styles.included}`}>Confirmed</span>
                  ) : canDecide && c.key !== 'unreadable' && !c.key.startsWith('module.') ? (
                    <AgeConfirm
                      label={c.label}
                      onConfirm={() => actions.confirm('Age', c.key)}
                      isSaving={decide.isPending}
                    />
                  ) : (
                    <span className={`${styles.badge} ${styles.attention}`}>Not confirmed</span>
                  )}
                </li>
              ))}
            </ul>
          </section>
        )}

        {copy.sections.map((section) => (
          <section key={section.title} className={styles.card} aria-labelledby={`section-${section.title}`}>
            <h2 id={`section-${section.title}`} className={styles.cardTitle}>
              {section.title}
            </h2>
            <ul className={styles.elements}>
              {section.elements.map((e) => (
                <CopyElementRow
                  key={e.key}
                  isSuspect={suspects.has(involvementOf(e.key) ?? '')}
                  hasRulingStep={copy.hasRulingStep}
                  canRecordPseudonym={canPseudonym && draft && !copy.refusal}
                  element={e}
                  reasons={copy.reasons}
                  canDecide={canDecide}
                  isSaving={decide.isPending}
                  actions={actions}
                />
              ))}
            </ul>
          </section>
        ))}

        {/* No preview of a copy the law bars: it would look like a public copy of a report that cannot be released. */}
        {copy.status === 'Draft' && !copy.refusal && <CopyPreview copy={copy} />}
      </div>

      <ConfirmDialog
        isOpen={confirmIssue}
        title="Issue this copy?"
        confirmLabel="Issue the copy"
        onCancel={() => setConfirmIssue(false)}
        onConfirm={() => {
          setConfirmIssue(false);
          issue.mutate();
        }}
      >
        <p>
          The PDF is drawn from the record as it stands now, with the decisions above, and stored as issued. An issued
          copy cannot be recalled.
        </p>
        <p>The issue is refused if anything changed since it was decided; decide it again then.</p>
      </ConfirmDialog>
      {discarding && (
        <ReasonDialog
          title="Discard this copy"
          label="Why it is discarded"
          submitLabel="Discard the copy"
          version={copy.version}
          onSend={async (body) => {
            await replace(await discardCopy(copy.id, body));
            setNotice('The copy is discarded.');
          }}
          onClose={() => setDiscarding(false)}
        />
      )}
      {pseudonymFor && (
        <PseudonymDialog
          personLabel={pseudonymFor.label.replace(/, name$/, '')}
          bases={copy.pseudonymBases ?? []}
          today={today}
          onSend={async (body) => {
            await recordPseudonym(pseudonymFor.involvementId, body);
            await queryClient.invalidateQueries({ queryKey: releaseKeys.copy(copy.id) });
            await queryClient.invalidateQueries({ queryKey: releaseKeys.pseudonyms(copy.incidentId) });
            setNotice('The pseudonym is recorded. Every copy shows it in place of the name.');
          }}
          onClose={() => setPseudonymFor(undefined)}
        />
      )}
    </>
  );
}

function AgeConfirm({ label, onConfirm, isSaving }: { label: string; onConfirm: () => void; isSaving: boolean }) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <Button onPress={() => setOpen(true)} isDisabled={isSaving}>
        Confirm the age…
      </Button>
      <ConfirmDialog
        isOpen={open}
        title="Confirm the age"
        confirmLabel="I confirm"
        onCancel={() => setOpen(false)}
        onConfirm={() => {
          setOpen(false);
          onConfirm();
        }}
      >
        I confirm {label} was not under the age at the time. This is your attestation, recorded with your name.
      </ConfirmDialog>
    </>
  );
}

function IssuePanel({
  copy,
  canIssue,
  issued,
  preparedByText,
  timeZone,
  clock,
  isIssuing,
  onIssue,
}: {
  copy: ReleaseCopy;
  canIssue: boolean;
  issued: IssuedReleaseCopy | undefined;
  preparedByText: string;
  timeZone: string;
  clock: string;
  isIssuing: boolean;
  onIssue: () => void;
}) {
  // What the server will refuse at issue that the read's undecided count leaves out: an age still to confirm, and a
  // protected item withheld under the clerk's own reason (EnsureIssuable).
  const agesOutstanding = copy.requiredConfirmations.filter((c) => !c.confirmed).length;
  const protectionsOutstanding = copy.sections
    .flatMap((s) => s.elements)
    .filter((e) => isDecided(e) && protectionNotRecorded(e)).length;
  const waiting = copy.undecided + protectionsOutstanding;
  // A part the issuer cannot read is refused at issue even when someone who can read it decided it (release.unreadable).
  const unreadable = copy.sections.flatMap((s) => s.elements).filter((e) => e.protection === 'Unreadable').length;
  if (copy.status === 'Discarded')
    return (
      <StatusMessage kind="info" title="This copy was discarded">
        {copy.discardedAtUtc && `On ${formatInstant(utcInstant(copy.discardedAtUtc), timeZone, clock)}. `}It is kept,
        and nothing from it left the agency.
      </StatusMessage>
    );
  if (copy.status === 'Issued')
    return (
      <section className={styles.card} aria-labelledby="release-issued">
        <h2 id="release-issued" className={styles.cardTitle}>
          <FileCheck2 aria-hidden="true" className={styles.titleIcon} />
          Issued
        </h2>
        <dl className={styles.facts}>
          {copy.issuedAtUtc && (
            <div className={styles.fact}>
              <dt>Issued at</dt>
              <Dd>{formatInstant(utcInstant(copy.issuedAtUtc), timeZone, clock)}</Dd>
            </div>
          )}
          {issued && (
            <>
              <div className={styles.fact}>
                <dt>Output number</dt>
                <Dd className={styles.mono}>{issued.outputNumber}</Dd>
              </div>
              <div className={styles.fact}>
                <dt>Included and withheld</dt>
                <Dd>
                  {issued.included} included, {issued.withheld} withheld
                </Dd>
              </div>
              <div className={styles.fact}>
                <dt>SHA-256 of the stored file</dt>
                <Dd className={styles.mono}>{issued.sha256}</Dd>
              </div>
            </>
          )}
          <div className={styles.fact}>
            <dt>Prepared by</dt>
            <Dd>{preparedByText}</Dd>
          </div>
        </dl>
        <p className={styles.note}>
          The file downloads exactly as it was issued. Each download is recorded in the audit trail.
        </p>
        <DownloadPdfButton
          inline
          label="Download the issued copy (PDF)"
          busyLabel="Downloading…"
          failure="Could not download the copy"
          send={copyFile(copy.id)}
          fallbackName={`${copy.requestNumber}-${copy.sequence}.pdf`}
        />
      </section>
    );
  return (
    <section className={styles.card} aria-labelledby="release-issue">
      <h2 id="release-issue" className={styles.cardTitle}>
        <Gavel aria-hidden="true" className={styles.titleIcon} />
        Issue
      </h2>
      {copy.refusal ? (
        <p>
          This copy cannot be issued
          {copy.refusal === 'release.juvenile'
            ? ': the report concerns a juvenile in an offender role, arrested or cited, and is not released. Discard it.'
            : ': the report is not released.'}
        </p>
      ) : (
        <p>
          {waiting === 0
            ? 'Every item is decided.'
            : `${waiting} ${waiting === 1 ? 'item still waits' : 'items still wait'} for a decision.`}{' '}
          {unreadable > 0 &&
            `${unreadable} ${unreadable === 1 ? 'part is one' : 'parts are ones'} you cannot read: someone who can read ${unreadable === 1 ? 'it' : 'them'} must issue the copy. `}
          {agesOutstanding > 0 &&
            `${agesOutstanding} ${agesOutstanding === 1 ? "person's age is" : "people's ages are"} still to be confirmed. `}
          Prepared by {preparedByText}. Unless the agency&apos;s release separation setting allows it, nobody who
          prepared a copy may issue it: a second person reviews and issues, and the server refuses otherwise.
        </p>
      )}
      {canIssue ? (
        <Button
          variant="primary"
          onPress={onIssue}
          isPending={isIssuing}
          isDisabled={waiting > 0 || agesOutstanding > 0 || unreadable > 0 || Boolean(copy.refusal)}
        >
          <FileCheck2 aria-hidden="true" />
          Issue the copy…
        </Button>
      ) : (
        <p className={styles.note}>Issuing needs the release.issue permission.</p>
      )}
    </section>
  );
}
