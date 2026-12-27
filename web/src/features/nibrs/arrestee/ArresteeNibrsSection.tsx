// A citation's (classic retirement B6) or an arrest's (B11) NIBRS report, as the classic ArrestNibrsSection showed it
// (arrestee.ts says what each part is): how the record is reported, DE 41 and 42, the arrestee fields with the
// suggestions a blank takes, an editor for them while the record is edited, the other records of the apprehension, the
// linked incidents with the "reported as its arrestee" switch, the check's findings, and a Group B report's status with
// the state's answers. The server decides everything: a change is sent at once (the fields with Save NIBRS fields, a
// switch when it is pressed) and the report is read again after it, refused or not, so what shows is always the
// server's. The record's own save fills DE 43, 45 and 47 to 50 again from its person and charges, so a form opened on
// the report as it was is closed when the report changes under it.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient, type QueryFunctionContext, type QueryKey } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { AlertTriangle, Pencil, XCircle } from 'lucide-react';
import type { AgencySettings } from '../../../api/agency';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { CheckboxField, SelectField, TextField } from '../../../components/fields';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { LastSubmissionBlock } from '../../incidents/nibrs/LastSubmissionBlock';
import { SaveProblem } from '../../incidents/nibrs/NibrsFields';
import { ReportStatusPanel } from '../../incidents/nibrs/ReportStatusPanel';
import styles from '../../incidents/nibrs/nibrs.module.css';
import { recordArresteeAcceptance, recordArresteeDeletion } from './reportStatusApi';
import { nibrsKeys } from '../api';
import { todayIn } from '../../names/nameDisplay';
import {
  ageHint,
  armedWithText,
  arresteeFormFrom,
  codeOptions,
  codeText,
  formChanged,
  offenseOptions,
  offenseText,
  offersSecondWeapon,
  personText,
  recordNoun,
  statusNoun,
  reportKindText,
  toArresteeDetails,
  type ArresteeCodeLists,
  type ArresteeDetails,
  type ArresteeForm,
  type ArresteeKind,
  type ArresteeRecord,
  type ArresteeReport,
} from './arrestee';
import { Dd } from '../../../components/Value';

/**
 * A query's options as the owner's area builds them with `queryOptions`. `queryFn` is a method so a key-specific fetch
 * fits (methods are checked bivariantly), as NarrativesSection's list is.
 */
export interface OwnedQuery<T> {
  queryKey: QueryKey;
  queryFn?(context: QueryFunctionContext): T | Promise<T>;
}

export interface NibrsDraft {
  fields: boolean;
  any: boolean;
}

/** The record the report is about, and how the section reads and changes it (citationNibrs.ts for a citation). */
export interface ArresteeNibrsOwner {
  kind: ArresteeKind;
  recordId: string;
  report: OwnedQuery<ArresteeReport>;
  codeLists: OwnedQuery<ArresteeCodeLists>;
  save: (details: ArresteeDetails) => Promise<unknown>;
  setLink: (incidentId: string, reportAsArrestee: boolean) => Promise<unknown>;
  /** The record's write permission (citation.write): the fields and the switches are offered while it is edited. */
  mayWrite: boolean;
  /** The read's gate, asked when a fetch is decided: off once the record is deleted in this tab. */
  enabled: () => boolean;
}

export interface ArresteeNibrsSectionProps {
  owner: ArresteeNibrsOwner;
  user: CurrentUser;
  settings: AgencySettings;
  /** The record is being edited (its lock held): the NIBRS fields and the switches follow its edit rules. */
  editing: boolean;
  /** The lock's noteActivity, so typing here keeps the record's lock. */
  onActivity?: () => void;
  /**
   * What is typed and not saved: `fields` the arrestee fields, which go under the record's lock (so its edit stays open
   * for them), `any` those or the state's answer, which needs no lock (leaving the screen asks for either).
   */
  onDraft?: (draft: NibrsDraft) => void;
}

const formId = 'arrestee-nibrs';

/** Where another record of the apprehension opens: its React screen, at its NIBRS section. */
function RecordLink({ record }: { record: ArresteeRecord }) {
  if (record.kind === 'Citation')
    return (
      <Link to="/citations/$citationId" params={{ citationId: record.id }} hash="sec-nibrs">
        Citation {record.number}
      </Link>
    );
  return (
    <Link to="/arrests/$arrestId" params={{ arrestId: record.id }} hash="sec-nibrs">
      Arrest {record.number}
    </Link>
  );
}

export function ArresteeNibrsSection({
  owner,
  user,
  settings,
  editing,
  onActivity,
  onDraft,
}: ArresteeNibrsSectionProps) {
  const queryClient = useQueryClient();
  const { data: report, error } = useQuery({ ...owner.report, enabled: owner.enabled });
  // National lists that change only with a release: read once a session.
  const { data: lists, error: listsError } = useQuery({ ...owner.codeLists, staleTime: Infinity });
  const canWrite = editing && owner.mayWrite;
  const noun = recordNoun(owner.kind);

  // The form and the report it was opened on: a newer report (the record's save refilled it) closes it.
  const [open, setOpen] = useState<{ form: ArresteeForm; opened: ArresteeForm; on: string }>();
  const [saving, setSaving] = useState(false);
  const [problem, setProblem] = useState<{ error: unknown; n: number }>();
  // The form was closed because the report changed under it: said once, until the next action.
  const [closedMeanwhile, setClosedMeanwhile] = useState(false);
  const [done, setDone] = useState<{ text: string; n: number }>();
  const [statusDraft, setStatusDraft] = useState(false);
  const [busyLink, setBusyLink] = useState<string>();
  const doneRef = useRef<HTMLDivElement>(null);
  const problemRef = useRef<HTMLDivElement>(null);
  const say = (text: string) => setDone((d) => ({ text, n: (d?.n ?? 0) + 1 }));
  const fail = (e: unknown) => setProblem((p) => ({ error: e, n: (p?.n ?? 0) + 1 }));

  const detailsKey = report ? JSON.stringify(report.details) : '';
  // Leaving edit mode drops an open form, as the classic section did; so does a report changed under it.
  if (open && !saving && (!canWrite || (report && open.on !== detailsKey))) {
    setOpen(undefined);
    if (canWrite) setClosedMeanwhile(true);
  }

  const typed = open !== undefined && formChanged(open.form, open.opened);
  useEffect(() => {
    onDraft?.({ fields: typed, any: typed || statusDraft });
    return () => onDraft?.({ fields: false, any: false });
  }, [typed, statusDraft, onDraft]);
  useEffect(() => {
    if (done) focusWhenPresent(() => doneRef.current);
  }, [done]);
  useEffect(() => {
    if (problem || closedMeanwhile) focusWhenPresent(() => problemRef.current);
  }, [problem, closedMeanwhile]);
  // A link to #sec-nibrs (the work queue, an incident's arrestee) lands before this section has loaded: once the report
  // is here, go to it.
  const landed = useRef(false);
  useEffect(() => {
    if (landed.current || !report || window.location.hash !== '#sec-nibrs') return;
    landed.current = true;
    document.getElementById('sec-nibrs')?.scrollIntoView?.();
  }, [report]);

  const reread = () => queryClient.invalidateQueries({ queryKey: owner.report.queryKey });

  if (error) return <ProblemMessage error={error} action="Could not load the NIBRS report" />;
  if (listsError) return <ProblemMessage error={listsError} action="Could not load the NIBRS code lists" />;
  if (!report || !lists) return <p aria-busy="true">Loading the NIBRS report…</p>;

  const d = report.details;
  const s = report.suggestions;
  const setForm = (change: (f: ArresteeForm) => ArresteeForm) => {
    onActivity?.();
    setOpen((o) => (o ? { ...o, form: change(o.form) } : o));
  };

  const startEdit = () => {
    const form = arresteeFormFrom(d);
    setProblem(undefined);
    setDone(undefined);
    setClosedMeanwhile(false);
    setOpen({ form, opened: form, on: detailsKey });
    onActivity?.();
    focusWhenPresent(() =>
      document.querySelector<HTMLElement>(`#${formId} button:not([data-info-tip]), #${formId} input`),
    );
  };
  const cancel = () => {
    setOpen(undefined);
    setProblem(undefined);
    focusWhenPresent(() => document.getElementById(`${formId}-edit`));
  };
  const save = async () => {
    if (!open || saving) return;
    setSaving(true);
    setProblem(undefined);
    try {
      await owner.save(toArresteeDetails(open.form, owner.kind, lists));
      setOpen(undefined);
      say('The NIBRS fields are saved.');
    } catch (e) {
      fail(e);
    } finally {
      setSaving(false);
    }
    // Read again either way: the server fills blanks from the suggestions, and a refusal may follow a change elsewhere.
    await reread().catch(() => undefined);
  };
  const setLink = async (incidentId: string, incidentNum: string, on: boolean) => {
    if (busyLink) return;
    onActivity?.();
    setBusyLink(incidentId);
    setProblem(undefined);
    setClosedMeanwhile(false);
    try {
      await owner.setLink(incidentId, on);
      say(
        on
          ? `The ${noun} is reported as the arrestee of incident ${incidentNum}.`
          : `The ${noun} is no longer reported as the arrestee of incident ${incidentNum}.`,
      );
    } catch (e) {
      fail(e);
    } finally {
      setBusyLink(undefined);
    }
    // The switch shows what the server holds, refused or not; the incident's clearance follows it.
    await Promise.all([
      reread().catch(() => undefined),
      queryClient.invalidateQueries({ queryKey: ['incidents'] }).catch(() => undefined),
    ]);
  };

  // After the state's answer: the report, and the work queue and submission lists that open a row here, so going back
  // does not show it as still to resubmit or delete (as the incident's section does).
  const answerRecorded = async () => {
    void queryClient.invalidateQueries({ queryKey: nibrsKeys.all });
    await reread().catch(() => undefined);
  };
  const others = report.records.filter((r) => r.id !== owner.recordId);
  const status = report.reportStatus;
  const juvenileShown = d.isJuvenile || Boolean(d.juvenileDisposition);

  return (
    <div className={styles.stack}>
      <p>
        {(report.errorCount ?? 0) > 0 && (
          <>
            <span className={[styles.tag, styles.tagDanger].join(' ')}>{report.errorCount} to fix</span>{' '}
          </>
        )}
        {reportKindText(report, owner.kind)}
      </p>
      {(report.transactionNumber || report.arrestDate) && (
        <div>
          <p>
            {report.transactionNumber && (
              <>
                Transaction number (DE 41): <span className={styles.mono}>{report.transactionNumber}</span>
              </>
            )}
            {report.transactionNumber && report.arrestDate && ' · '}
            {report.arrestDate && <>Arrest date (DE 42): {report.arrestDate}</>}
          </p>
          {report.isPrimary === false && (
            <p className={styles.muted}>
              Another record of this apprehension supplies DE 41 to DE 52; this one&rsquo;s fields are not reported.
            </p>
          )}
        </div>
      )}

      {done && (
        <div ref={doneRef} tabIndex={-1}>
          <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
            {done.text}
          </StatusMessage>
        </div>
      )}
      {(problem || closedMeanwhile) && (
        <div ref={problemRef} tabIndex={-1}>
          {problem ? (
            <SaveProblem
              error={problem.error}
              action="Could not change the NIBRS report"
              onDismiss={() => setProblem(undefined)}
            />
          ) : (
            <StatusMessage kind="warning" dismissible onDismiss={() => setClosedMeanwhile(false)}>
              The NIBRS fields changed meanwhile (saving the {noun} fills them again from its person and charges). What
              you typed was not saved: open them again to change them.
            </StatusMessage>
          )}
        </div>
      )}

      {open ? (
        <section id={formId} className={styles.subform} aria-labelledby={`${formId}-title`}>
          <h3 id={`${formId}-title`} className={styles.blockTitle}>
            Arrestee fields
          </h3>
          <p className={styles.muted}>Blank fields take the suggestions shown when you save.</p>
          <div className={styles.fieldGrid}>
            {owner.kind === 'Arrest' && (
              <SelectField
                id={`${formId}-type`}
                label="Type of arrest (DE 43)"
                options={codeOptions(lists.typeOfArrest, open.form.typeOfArrest, s.typeOfArrest)}
                selectedKey={open.form.typeOfArrest}
                onSelectionChange={(v) => setForm((f) => ({ ...f, typeOfArrest: v }))}
              />
            )}
            <SelectField
              id={`${formId}-offense`}
              label="Arrest offense (DE 45)"
              options={offenseOptions(
                lists,
                s.arrestOffenseCandidates,
                open.form.arrestOffenseCode,
                s.arrestOffenseCode,
              )}
              selectedKey={open.form.arrestOffenseCode}
              onSelectionChange={(v) => setForm((f) => ({ ...f, arrestOffenseCode: v }))}
            />
            {([0, 1] as const).map((i) =>
              i === 1 && !offersSecondWeapon(lists, open.form) ? null : (
                <div key={i}>
                  <SelectField
                    id={`${formId}-armed-${i}`}
                    label={`Armed with (DE 46), ${i === 0 ? 'first' : 'second'}`}
                    options={codeOptions(lists.armedWith, open.form.armed[i].code)}
                    selectedKey={open.form.armed[i].code}
                    onSelectionChange={(v) =>
                      setForm((f) => {
                        const armed: ArresteeForm['armed'] = [{ ...f.armed[0] }, { ...f.armed[1] }];
                        armed[i] = { code: v, automatic: armed[i].automatic && lists.automaticWeapons.includes(v) };
                        // The first cleared: the second moves up, so no weapon is left with an empty one above it.
                        if (i === 0 && v === '') return { ...f, armed: [armed[1], { code: '', automatic: false }] };
                        return { ...f, armed };
                      })
                    }
                  />
                  {lists.automaticWeapons.includes(open.form.armed[i].code) && (
                    <CheckboxField
                      id={`${formId}-armed-${i}-automatic`}
                      label={`Automatic (${i === 0 ? 'first' : 'second'} weapon)`}
                      isSelected={open.form.armed[i].automatic}
                      onChange={(on) =>
                        setForm((f) => {
                          const armed: ArresteeForm['armed'] = [{ ...f.armed[0] }, { ...f.armed[1] }];
                          armed[i] = { ...armed[i], automatic: on };
                          return { ...f, armed };
                        })
                      }
                    />
                  )}
                </div>
              ),
            )}
            <TextField
              id={`${formId}-age`}
              label="Age (DE 47)"
              value={open.form.age}
              onChange={(v) => setForm((f) => ({ ...f, age: v }))}
              maxLength={4}
              spellCheck={false}
              autoComplete="off"
              description={s.age ? `Blank takes ${s.age}.` : undefined}
              help={ageHint(lists)}
            />
            <SelectField
              id={`${formId}-sex`}
              label="Sex (DE 48)"
              options={codeOptions(lists.sex, open.form.sex, s.sex)}
              selectedKey={open.form.sex}
              onSelectionChange={(v) => setForm((f) => ({ ...f, sex: v }))}
            />
            <SelectField
              id={`${formId}-race`}
              label="Race (DE 49)"
              options={codeOptions(lists.race, open.form.race, s.race)}
              selectedKey={open.form.race}
              onSelectionChange={(v) => setForm((f) => ({ ...f, race: v }))}
            />
            <SelectField
              id={`${formId}-ethnicity`}
              label="Ethnicity (DE 50)"
              options={codeOptions(lists.ethnicity, open.form.ethnicity, s.ethnicity)}
              selectedKey={open.form.ethnicity}
              onSelectionChange={(v) => setForm((f) => ({ ...f, ethnicity: v }))}
            />
            <SelectField
              id={`${formId}-resident`}
              label="Resident status (DE 51)"
              options={codeOptions(lists.residentStatus, open.form.residentStatus)}
              selectedKey={open.form.residentStatus}
              onSelectionChange={(v) => setForm((f) => ({ ...f, residentStatus: v }))}
            />
            <SelectField
              id={`${formId}-juvenile`}
              label="Disposition under 18 (DE 52)"
              description="Only for an arrestee under 18."
              options={codeOptions(lists.juvenileDisposition, open.form.juvenileDisposition)}
              selectedKey={open.form.juvenileDisposition}
              onSelectionChange={(v) => setForm((f) => ({ ...f, juvenileDisposition: v }))}
            />
          </div>
          <div className={styles.actions}>
            <Button variant="primary" onPress={() => void save()} isPending={saving}>
              {saving ? 'Saving…' : 'Save NIBRS fields'}
            </Button>
            <Button onPress={cancel} isDisabled={saving}>
              Cancel
            </Button>
          </div>
        </section>
      ) : (
        <>
          <dl className={styles.facts}>
            <div className={styles.fact}>
              <dt>Type of arrest (DE 43)</dt>
              <Dd>
                {owner.kind === 'Citation'
                  ? codeText(lists.typeOfArrest, 'S')
                  : codeText(lists.typeOfArrest, d.typeOfArrest, s.typeOfArrest)}
              </Dd>
            </div>
            <div className={styles.fact}>
              <dt>Arrest offense (DE 45)</dt>
              <Dd>{offenseText(lists, d.arrestOffenseCode, s.arrestOffenseCode)}</Dd>
            </div>
            <div className={styles.fact}>
              <dt>Armed with (DE 46)</dt>
              <Dd>{armedWithText(lists, d)}</Dd>
            </div>
            <div className={styles.fact}>
              <dt>Age, sex, race, ethnicity (DE 47 to 50)</dt>
              <Dd>{personText(lists, d, s)}</Dd>
            </div>
            <div className={styles.fact}>
              <dt>Resident status (DE 51)</dt>
              <Dd>{codeText(lists.residentStatus, d.residentStatus)}</Dd>
            </div>
            {juvenileShown && (
              <div className={styles.fact}>
                <dt>Disposition under 18 (DE 52)</dt>
                <Dd>{codeText(lists.juvenileDisposition, d.juvenileDisposition)}</Dd>
              </div>
            )}
          </dl>
          {canWrite && (
            <div className={styles.actions}>
              <Button id={`${formId}-edit`} onPress={startEdit}>
                <Pencil aria-hidden="true" />
                Edit NIBRS fields
              </Button>
            </div>
          )}
        </>
      )}

      {others.length > 0 && (
        <p>
          The same apprehension:{' '}
          {others.map((r, i) => (
            <span key={r.id}>
              {i > 0 && ', '}
              <RecordLink record={r} />
            </span>
          ))}
        </p>
      )}

      {report.incidents.length > 0 && (
        <section className={styles.block} aria-labelledby="arrestee-nibrs-incidents">
          <h3 id="arrestee-nibrs-incidents" className={styles.blockTitle}>
            Linked incidents
          </h3>
          <ul className={styles.entries}>
            {report.incidents.map((incident, i) => {
              const incidentId = incident.incidentId;
              const label = incident.incidentNum ?? '';
              return (
                <li key={incidentId ?? `hidden-${i}`} className={styles.entry}>
                  <div className={styles.entryHead}>
                    {incident.canOpen && incident.incidentRecordNumber != null ? (
                      <Link
                        to="/incidents/by-number/$recordNumber"
                        params={{ recordNumber: String(incident.incidentRecordNumber) }}
                      >
                        Incident {label}
                      </Link>
                    ) : (
                      <span className={styles.muted}>An incident you cannot open</span>
                    )}
                    {incident.sequenceLabel ? (
                      <span>
                        Arrestee {incident.sequenceLabel} (DE 44:{' '}
                        {codeText(lists.multipleArresteeSegments, incident.multipleArresteeIndicator).replace(
                          /^[A-Z] = /,
                          '',
                        )}
                        )
                      </span>
                    ) : (
                      incident.canOpen &&
                      !incident.reportsGroupA && <span className={styles.muted}>reports no Group A offense yet</span>
                    )}
                  </div>
                  {canWrite && incident.canOpen && incidentId && hasPermission(user, Permissions.incidentRead) ? (
                    <CheckboxField
                      id={`arrestee-nibrs-report-${incidentId}`}
                      label={`Reported as the arrestee of incident ${label}`}
                      isSelected={incident.reportAsArrestee}
                      isDisabled={busyLink !== undefined || open !== undefined}
                      onChange={(on) => void setLink(incidentId, label, on)}
                    />
                  ) : (
                    <p>{incident.reportAsArrestee ? 'Reported as its arrestee' : 'Not reported as its arrestee'}</p>
                  )}
                </li>
              );
            })}
          </ul>
        </section>
      )}

      {report.findings.length > 0 && (
        <section className={styles.block} aria-labelledby="arrestee-nibrs-findings">
          <h3 id="arrestee-nibrs-findings" className={styles.blockTitle}>
            NIBRS check
          </h3>
          <ul className={styles.findings}>
            {report.findings.map((f, i) => {
              const isError = f.severity === 'Error';
              return (
                <li key={`${f.errorNumber}-${f.itemId ?? ''}-${i}`} className={styles.finding}>
                  {isError ? <XCircle aria-hidden="true" /> : <AlertTriangle aria-hidden="true" />}
                  <div>
                    <p>
                      <span className={[styles.tag, isError ? styles.tagDanger : styles.tagWarning].join(' ')}>
                        {isError ? 'Error' : 'Warning'}
                      </span>{' '}
                      <strong>{f.itemLabel}</strong>: {f.message}
                    </p>
                    <p className={styles.source}>{f.sourceLabel ?? f.errorNumber}</p>
                  </div>
                </li>
              );
            })}
          </ul>
        </section>
      )}

      {report.reportStatus && report.reportStatus.sourceId !== owner.recordId && (
        <p className={styles.muted}>
          {heldBy(report.records, report.reportStatus.sourceId, report.reportStatus.sourceKind)}
        </p>
      )}
      {status && (
        <ReportStatusPanel
          status={status}
          // The status is the apprehension's: its report may be held by another of its records (reportStatusApi.ts).
          record={statusNoun(status.sourceKind, noun)}
          canRecord={hasPermission(user, Permissions.nibrsReport)}
          today={todayIn(settings.timeZoneId)}
          hotkeys={settings.hotkeys}
          onDraft={setStatusDraft}
          recordAcceptance={async (expectedFingerprint, acceptedOn, reference) => {
            await recordArresteeAcceptance(status, { expectedFingerprint, acceptedOn, reference });
            await answerRecorded();
          }}
          recordDeletion={async (deletedOn) => {
            await recordArresteeDeletion(status, deletedOn);
            await answerRecorded();
          }}
          reread={reread}
          onRecorded={say}
        />
      )}
      {report.reportStatus?.lastSubmission && <LastSubmissionBlock last={report.reportStatus.lastSubmission} />}
      {!canWrite && owner.mayWrite && !editing && (
        <p className={styles.muted}>
          The NIBRS fields and the incidents&rsquo; switches change while the {noun} is edited.
        </p>
      )}
    </div>
  );
}

/** Which record of the apprehension holds the report whose status is shown, when it is not the one on screen. */
function heldBy(records: ArresteeReport['records'], sourceId: string, sourceKind: string): string {
  const held = records.find((r) => r.id === sourceId);
  const noun = statusNoun(sourceKind, 'arrest');
  const name = held?.recordNumber != null ? `${noun} #${held.recordNumber}` : `another ${noun} of this apprehension`;
  return `The apprehension is reported once: its report is held by ${name}, and the state's answers below are recorded on it.`;
}
