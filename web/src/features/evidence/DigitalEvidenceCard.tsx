// The incident's digital evidence (roadmap 1.11 PR 10a, D22; /api/v1/incidents/{id}/digital-evidence): the recordings other systems
// hold that the report names (body and in-car cameras, interview rooms). The app keeps the system's own id and never the file: the
// link is the server's, built from the agency's address for that system, and opens the other system in a new tab, where the
// user signs in as they do there. A reference is never edited: one recorded wrongly is withdrawn with the reason and added again.
// An id that would name a victim with a pseudonym is withheld by the server, and the card says so. Part of the report, not of the
// property room: records.read and records.write, whatever the evidence module's switch. Only a voided, archived or deleted
// report takes no change.
import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { queryOptions, useQuery, useQueryClient } from '@tanstack/react-query';
import { ExternalLink, Plus } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { api, unwrap } from '../../api/client';
import { unlessDeleted } from '../../api/deletedRecords';
import { picklistQuery } from '../../api/lookups';
import type { components } from '../../api/schema.gen';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DateTimeField } from '../../components/DateTimeField';
import { ErrorSummary, Form, fieldId } from '../../components/form';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { checkPastTime, needsOccurrence, occurredAtIso, type Occurrence } from './actTime';
import { codeLabel, personText } from './display';
import { asFieldErrors, type Errors } from './formErrors';
import { useFormSend } from './useFormSend';
import styles from './evidence.module.css';

type Incident = components['schemas']['IncidentDto'];
type Reference = components['schemas']['DigitalEvidenceReferenceDto'];
type AddRequest = components['schemas']['AddDigitalEvidenceRequest'];

const picklists = { system: 'DigitalEvidenceSystem', category: 'DigitalEvidenceCategory' } as const;

const keyOf = (incidentId: string) => ['incidents', 'digital-evidence', incidentId] as const;

export const digitalEvidenceQuery = (incidentId: string, includeWithdrawn: boolean) =>
  queryOptions({
    queryKey: [...keyOf(incidentId), { includeWithdrawn }],
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/incidents/{id}/digital-evidence', {
          signal,
          params: { path: { id: incidentId }, query: { includeWithdrawn } },
        }),
      ),
  });

const addReference = (id: string, body: AddRequest) =>
  unwrap(() => api.POST('/api/v1/incidents/{id}/digital-evidence', { params: { path: { id } }, body }));

const withdrawReference = (id: string, referenceId: string, reason: string) =>
  unwrap(() =>
    api.POST('/api/v1/incidents/{id}/digital-evidence/{referenceId}/withdraw', {
      params: { path: { id, referenceId } },
      body: { reason },
    }),
  );

/** Whether recordings may be named on the report and withdrawn from it, as far as the screen can tell. */
export const mayChangeDigitalEvidence = (incident: Incident, user: CurrentUser) =>
  hasPermission(user, Permissions.recordsWrite) &&
  !incident.isDeleted &&
  !incident.isVoided &&
  incident.status !== 'Archived';

export function DigitalEvidenceCard({
  incident,
  settings,
  user,
  startAdding = false,
}: {
  incident: Incident;
  settings: AgencySettings;
  user: CurrentUser;
  /** Opens with its Add form showing: the part was folded, and its button on the card pressed (components/EmptyParts). */
  startAdding?: boolean | undefined;
}) {
  const queryClient = useQueryClient();
  const [showWithdrawn, setShowWithdrawn] = useState(false);
  const [adding, setAdding] = useState(startAdding);
  const [withdrawing, setWithdrawing] = useState<Reference>();
  const [done, setDone] = useState<string>();
  const doneRef = useRef<HTMLDivElement>(null);
  const addButton = useRef<HTMLButtonElement>(null);
  const { data, error } = useQuery({
    ...digitalEvidenceQuery(incident.id, showWithdrawn),
    enabled: unlessDeleted(queryClient, ['incidents', 'detail', incident.id]),
  });
  const canReadPicklists = hasPermission(user, Permissions.picklistRead);
  const systems = useQuery({ ...picklistQuery(picklists.system), enabled: canReadPicklists });
  const categories = useQuery({ ...picklistQuery(picklists.category), enabled: canReadPicklists });
  const canChange = mayChangeDigitalEvidence(incident, user);
  const systemLabel = codeLabel(systems.data);
  const categoryLabel = codeLabel(categories.data);
  const when = (utc: string) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);
  const changed = async (text: string) => {
    await queryClient.invalidateQueries({ queryKey: keyOf(incident.id) });
    setAdding(false);
    setWithdrawing(undefined);
    setDone(text);
    requestAnimationFrame(() => doneRef.current?.focus());
  };

  return (
    <section className={styles.card} aria-labelledby="sec-digital-evidence">
      <h2 id="sec-digital-evidence" tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
        Digital evidence
      </h2>
      <div ref={doneRef} tabIndex={-1}>
        {done && (
          <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
            {done}
          </StatusMessage>
        )}
      </div>
      {error && !data ? (
        <ProblemMessage error={error} action="Could not load the digital evidence" />
      ) : !data ? (
        <p aria-busy="true" className={styles.muted}>
          Loading…
        </p>
      ) : data.length === 0 ? (
        <p className={styles.muted}>No recording in another system is named on this report.</p>
      ) : (
        <ul className={styles.chain} aria-labelledby="sec-digital-evidence">
          {data.map((reference) => (
            <li key={reference.id} className={styles.event}>
              <div className={styles.eventHead}>
                <span className={styles.eventKind}>{systemLabel(reference.systemCode)}</span>
                <span>{categoryLabel(reference.categoryCode)}</span>
                {reference.withdrawnAtUtc && (
                  <span className={`${styles.badge} ${styles.badgeNeutral}`}>Withdrawn</span>
                )}
              </div>
              <p>Captured {when(reference.capturedAtUtc)}</p>
              <p>
                {reference.externalIdWithheld ? (
                  <span className={styles.muted}>Its id is withheld: it names a victim shown by a pseudonym.</span>
                ) : (
                  <>
                    Id in that system: <span className={styles.mono}>{reference.externalId}</span>
                  </>
                )}
              </p>
              {reference.link && /^https?:\/\//i.test(reference.link) && (
                <a className={styles.targetLink} href={reference.link} target="_blank" rel="noopener noreferrer">
                  <ExternalLink aria-hidden="true" size={16} />
                  <span>
                    Open it in {systemLabel(reference.systemCode)}
                    <span className="sr-only"> (opens in a new tab)</span>
                  </span>
                </a>
              )}
              {reference.sha256 && (
                <p className={styles.hash}>
                  SHA-256: <span className={styles.mono}>{reference.sha256}</span>
                </p>
              )}
              <p className={styles.muted}>
                Added {when(reference.recordedAtUtc)} by {personText(reference.recordedByName)}
              </p>
              {reference.withdrawnAtUtc && (
                <p>
                  Withdrawn {when(reference.withdrawnAtUtc)} by {personText(reference.withdrawnByName)}
                  {reference.withdrawalReason && `: ${reference.withdrawalReason}`}
                </p>
              )}
              {canChange && !reference.withdrawnAtUtc && (
                <div className={styles.actions}>
                  <Button variant="quiet" onPress={() => setWithdrawing(reference)}>
                    Withdraw
                    <span className="sr-only">
                      {' '}
                      the {systemLabel(reference.systemCode)} recording captured {when(reference.capturedAtUtc)}
                    </span>
                  </Button>
                </div>
              )}
            </li>
          ))}
        </ul>
      )}
      <CheckboxField label="Show those withdrawn" isSelected={showWithdrawn} onChange={setShowWithdrawn} />
      {canChange &&
        (adding ? (
          <AddForm
            incidentId={incident.id}
            settings={settings}
            systems={systems.data ?? []}
            categories={categories.data ?? []}
            onAdded={() => changed('The recording is named on the report.')}
            onCancel={() => {
              setAdding(false);
              requestAnimationFrame(() => addButton.current?.focus());
            }}
          />
        ) : (
          <div className={styles.actions}>
            <Button
              ref={addButton}
              onPress={() => {
                setAdding(true);
                setDone(undefined);
              }}
            >
              <Plus aria-hidden="true" />
              Add a recording
            </Button>
          </div>
        ))}
      <FormDialog
        isOpen={withdrawing !== undefined}
        title="Withdraw the recording"
        onCancel={() => setWithdrawing(undefined)}
      >
        {withdrawing && (
          <WithdrawForm
            incidentId={incident.id}
            reference={withdrawing}
            onWithdrawn={() => changed('The recording is withdrawn from the report.')}
            onKeep={() => setWithdrawing(undefined)}
          />
        )}
      </FormDialog>
    </section>
  );
}

function AddForm({
  incidentId,
  settings,
  systems,
  categories,
  onAdded,
  onCancel,
}: {
  incidentId: string;
  settings: AgencySettings;
  systems: { value: string; label: string }[];
  categories: { value: string; label: string }[];
  onAdded: () => Promise<void>;
  onCancel: () => void;
}) {
  const formId = `digital-${useId().replace(/:/g, '')}`;
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus(), []);
  const zone = settings.timeZoneId;
  const [v, setV] = useState<Record<string, string>>({});
  const [occurrence, setOccurrence] = useState<Occurrence>('');
  const form = useFormSend(
    (key) =>
      ({
        systemcode: 'system',
        externalid: 'externalId',
        categorycode: 'category',
        capturedatutc: 'when',
        capturedat: 'when',
        sha256: 'sha256',
      })[key],
    {
      'digital-evidence.system': 'system',
      'digital-evidence.category': 'category',
      'digital-evidence.captured-at': 'when',
      'digital-evidence.duplicate': 'externalId',
    },
  );
  const { errors } = form;
  const set = (name: string, value: string) => {
    setV((prev) => ({ ...prev, [name]: value }));
    form.clear(name);
  };
  useReportUnsaved(Object.values(v).some((x) => x.trim() !== ''));
  const text = (name: string) => (v[name] ?? '').trim();

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    const found: Errors = {};
    if (!text('system')) found.system = 'Choose the system that holds it.';
    if (!text('externalId')) found.externalId = 'Enter the id that system gave it.';
    if (!text('category')) found.category = 'Choose what it shows.';
    const time = checkPastTime(v.when ?? '', occurrence, zone, settings);
    if (!v.when) found.when = 'Enter when it was captured.';
    else if (time) found[time.field] = time.message;
    if (text('sha256') && !/^[0-9a-f]{64}$/i.test(text('sha256')))
      found.sha256 = 'A SHA-256 is 64 digits and letters a to f.';
    await form.send(found, async () => {
      await addReference(incidentId, {
        systemCode: text('system'),
        externalId: text('externalId'),
        categoryCode: text('category'),
        capturedAt: occurredAtIso(v.when ?? '', occurrence, zone, settings) ?? null,
        sha256: text('sha256') || null,
      });
      await onAdded();
    });
  };
  const id = (name: string) => fieldId(formId, name);
  const pick = (items: { value: string; label: string }[]) => items.map((i) => ({ id: i.value, label: i.label }));
  return (
    <Form id={formId} label="Add a recording" onSubmit={(e) => void submit(e)} className={styles.subform}>
      <h3 ref={heading} tabIndex={-1} className={styles.subformTitle}>
        Add a recording
      </h3>
      <ErrorSummary
        formId={formId}
        errors={asFieldErrors(errors)}
        labels={{
          system: 'System',
          externalId: 'Id in that system',
          category: 'What it shows',
          when: 'When it was captured',
          whenChoice: 'Which time',
          sha256: 'SHA-256',
        }}
        other={form.other}
        submitCount={form.submitCount}
      />
      {form.problem !== undefined && (
        <ProblemMessage error={form.problem} action="It was not added" onDismiss={form.dismiss} />
      )}
      <SelectField
        id={id('system')}
        label="System"
        isRequired
        options={pick(systems)}
        selectedKey={v.system}
        onSelectionChange={(key) => set('system', key)}
        placeholder="Choose the system that holds it"
        error={errors.system}
      />
      <TextField
        id={id('externalId')}
        label="Id in that system"
        isRequired
        help="The id the system gave the recording, not its web address and not a person’s name."
        value={v.externalId ?? ''}
        onChange={(x) => set('externalId', x)}
        maxLength={100}
        mono
        spellCheck={false}
        error={errors.externalId}
      />
      <SelectField
        id={id('category')}
        label="What it shows"
        isRequired
        options={pick(categories)}
        selectedKey={v.category}
        onSelectionChange={(key) => set('category', key)}
        placeholder="Choose what it shows"
        error={errors.category}
      />
      <DateTimeField
        id={id('when')}
        label="When it was captured"
        isRequired
        description={`In ${zone}.`}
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
          onSelectionChange={(key) => {
            setOccurrence(key as Occurrence);
            form.clear('whenChoice');
          }}
          error={errors.whenChoice}
        />
      )}
      <TextField
        id={id('sha256')}
        label="SHA-256"
        help="For an exported file, if the system gives one: it shows later that the file is the same one."
        value={v.sha256 ?? ''}
        onChange={(x) => set('sha256', x)}
        maxLength={80}
        mono
        spellCheck={false}
        error={errors.sha256}
      />
      <div className={styles.formActions}>
        <Button type="submit" variant="primary" isDisabled={form.busy} isPending={form.busy}>
          Add the recording
        </Button>
        <Button variant="quiet" onPress={onCancel} isDisabled={form.busy}>
          Cancel
        </Button>
      </div>
    </Form>
  );
}

const minReason = 5;

function WithdrawForm({
  incidentId,
  reference,
  onWithdrawn,
  onKeep,
}: {
  incidentId: string;
  reference: Reference;
  onWithdrawn: () => Promise<void>;
  onKeep: () => void;
}) {
  const formId = `withdraw-digital-${useId().replace(/:/g, '')}`;
  const [reason, setReason] = useState('');
  const form = useFormSend((key) => (key === 'reason' ? 'reason' : undefined));
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    const found: Errors =
      reason.trim().length < minReason ? { reason: `Say why, in ${minReason} characters or more.` } : {};
    await form.send(found, async () => {
      await withdrawReference(incidentId, reference.id, reason.trim());
      await onWithdrawn();
    });
  };
  return (
    <Form id={formId} label="Withdraw the recording" onSubmit={(e) => void submit(e)} className={styles.actForm}>
      <p>For one named on this report by mistake. It is kept, marked withdrawn, with your reason.</p>
      {form.problem !== undefined && (
        <ProblemMessage error={form.problem} action="It was not withdrawn" onDismiss={form.dismiss} />
      )}
      <TextField
        id={fieldId(formId, 'reason')}
        label="Reason"
        isRequired
        multiline
        rows={3}
        // eslint-disable-next-line jsx-a11y/no-autofocus -- the dialog pattern: focus starts on its first field
        autoFocus
        value={reason}
        onChange={(x) => {
          setReason(x);
          form.clear('reason');
        }}
        maxLength={500}
        error={form.errors.reason ?? form.other[0]}
      />
      <div className={styles.formActions}>
        <Button onPress={onKeep} isDisabled={form.busy}>
          Keep it
        </Button>
        <Button type="submit" variant="danger" isDisabled={form.busy} isPending={form.busy}>
          Withdraw it
        </Button>
      </div>
    </Form>
  );
}
