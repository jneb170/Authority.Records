// The read-only sections of the case page, in the removed classic page's order: the summary, the incident's exceptional
// clearance still standing on a reopened case, the approval banner, solvability, tasks, the activity log and the history. Each shows what the API returns and nothing it
// withholds (a null is left out, never shown as "none"; Documents/specs/web-cases.md, "Withheld, never none").
import type { ReactNode } from 'react';
import { Link } from '@tanstack/react-router';
import type { AgencySettings } from '../../api/agency';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import type { CaseActivity, CaseClosureRequest, CaseDetail, CaseHistoryEntry, CaseTask } from './api';
import { ageText, dispositionLabel, factorLabel, solvabilityFactors } from './caseCodes';
import { formatAgencyDate, formatInstantDate } from './caseTime';
import { CaseStatusBadge } from './CaseStatusBadge';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { clearanceMayChange, type IncidentState } from './caseActions';
import { isOpenStatus } from './caseCodes';
import type { StepContext } from './CaseSteps';
import { SolvabilityEditor, StrikeAction, TaskActions, useDoneMessage } from './CaseWorkItems';
import styles from './caseScreen.module.css';
import { Dd, StandIn } from '../../components/Value';

export interface SectionProps {
  detail: CaseDetail;
  settings: AgencySettings;
  userId: string;
  /** For the sections' own actions (tasks, entries, solvability): who is signed in, and the agency's clock. */
  work?: { user: CurrentUser; ctx: StepContext } | undefined;
}

const when = (settings: AgencySettings, utc: string) =>
  formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);
const day = (settings: AgencySettings, utc: string) => formatInstantDate(utc, settings.timeZoneId);

/** A titled card with the classic section's one-line explanation under its heading. */
export function Section({
  id,
  title,
  lead,
  children,
}: {
  id: string;
  title: string;
  lead?: string;
  children: ReactNode;
}) {
  return (
    <section className={styles.card} aria-labelledby={`${id}-title`} id={id}>
      <h2 id={`${id}-title`} className={styles.cardTitle} tabIndex={-1}>
        {title}
      </h2>
      {lead && <p className={styles.cardLead}>{lead}</p>}
      {children}
    </section>
  );
}

function Fact({ label, children, wide }: { label: string; children: ReactNode; wide?: boolean }) {
  return (
    <div className={wide ? styles.factWide : undefined}>
      <dt>{label}</dt>
      <Dd>{children}</Dd>
    </div>
  );
}

/** The summary card: where the case stands, who has it, and what is due. */
export function SummaryCard({
  detail,
  settings,
  incident,
  readsIncidents,
}: SectionProps & {
  incident: { id: string; recordNumber: number; status: string } | undefined;
  readsIncidents: boolean;
}) {
  const s = detail.summary;
  const assignedBefore = detail.history.some((h) => h.kind === 'Assignment');
  return (
    <section className={styles.card} aria-label="Case summary">
      <p className={styles.incidentSummary}>{s.incidentSummary || 'Incident'}</p>
      <dl className={styles.facts}>
        <Fact label="Status">
          <CaseStatusBadge status={s.status} />
          <span className={styles.muted}>{ageText(s.daysInStatus)} in this status</span>
        </Fact>
        <Fact label="Primary investigator">
          {s.primaryInvestigatorName ? (
            <span className={styles.strong}>{s.primaryInvestigatorName}</span>
          ) : (
            <StandIn>Unassigned</StandIn>
          )}
          {s.assignedAtUtc && <span className={styles.muted}>since {day(settings, s.assignedAtUtc)}</span>}
        </Fact>
        <Fact label="Unit">{s.assignedUnitName ?? '—'}</Fact>
        <Fact label="Screening">
          {s.awaitingScreening ? (
            <>
              <span className={styles.strong}>Waiting for a decision</span>
              <span className={styles.muted}>{ageText(s.ageDays)} since the report opened</span>
            </>
          ) : detail.screening ? (
            <>
              <span className={detail.screening.decision === 'Declined' ? styles.strong : undefined}>
                {detail.screening.decision === 'Declined' ? 'Screened out' : 'Screened in'}
                {detail.screening.declineReasonLabel ? `: ${detail.screening.declineReasonLabel}` : ''}
              </span>
              <span className={styles.muted}>
                {day(settings, detail.screening.screenedAtUtc)} by {detail.screening.screenedByName ?? 'Unknown user'}
              </span>
            </>
          ) : (
            <span className={styles.muted}>{assignedBefore ? 'Assigned without screening' : 'Not screened'}</span>
          )}
        </Fact>
        <Fact label="Opened">
          {when(settings, s.openedAtUtc)}
          <span className={styles.muted}>
            {ageText(s.ageDays)} {s.closedAtUtc ? 'open' : 'old'}
          </span>
        </Fact>
        <Fact label="Last activity">
          {s.lastActivityAtUtc ? (
            <span className={s.isStalled ? styles.warn : undefined}>{day(settings, s.lastActivityAtUtc)}</span>
          ) : (
            <span className={styles.muted}>None logged</span>
          )}
          {s.isStalled && typeof s.daysSinceActivity === 'number' && (
            <span className={styles.warn}>No activity for {ageText(s.daysSinceActivity)}</span>
          )}
        </Fact>
        <Fact label="Open tasks">
          {s.openTaskCount === 0 ? (
            <span className={styles.muted}>None</span>
          ) : (
            <>
              <span className={s.hasOverdueTask ? styles.warn : undefined}>{s.openTaskCount} open</span>
              {s.nextTaskDueOn && (
                <span className={s.hasOverdueTask ? styles.warn : styles.muted}>
                  {s.hasOverdueTask ? 'Overdue since' : 'Next due'} {formatAgencyDate(s.nextTaskDueOn)}
                </span>
              )}
            </>
          )}
        </Fact>
        {s.supplementDueOn && (
          <Fact label="Progress supplement">
            <span className={s.isSupplementOverdue ? styles.warn : undefined}>
              {s.isSupplementOverdue ? 'Overdue' : 'Due'} {formatAgencyDate(s.supplementDueOn)}
            </span>
            <span className={styles.muted}>Every {ageText(detail.supplementIntervalDays)} while active</span>
          </Fact>
        )}
        <Fact label="Report">
          {readsIncidents ? (
            <Link to="/incidents/$incidentId" params={{ incidentId: s.incidentId }}>
              Incident {s.incidentNum.trim() || `#${s.incidentRecordNumber}`}
            </Link>
          ) : (
            `Incident ${s.incidentNum.trim() || `#${s.incidentRecordNumber}`}`
          )}
          {incident && <span className={styles.muted}>Report status: {incident.status}</span>}
        </Fact>
        {s.disposition && (
          <Fact label={s.status === 'Suspended' ? 'Suspension reason' : 'Disposition'} wide>
            <span className={styles.strong}>{dispositionLabel(s.disposition)}</span>
            {detail.dispositionReason && <span className={styles.reason}>{detail.dispositionReason}</span>}
          </Fact>
        )}
      </dl>
      {s.status === 'Closed' && s.disposition === 'ClearedByArrest' && (
        <p className={styles.muted}>The disposition is the agency's record. It does not report a NIBRS clearance.</p>
      )}
    </section>
  );
}

/** Why an incident's clearance no longer changes, in a word. */
const endState = (incident: IncidentState) =>
  incident.isVoided || incident.status === 'Voided' ? 'voided' : incident.isDeleted ? 'deleted' : 'archived';

/**
 * The incident's exceptional clearance while its case is open again: reopening a case does not remove it, so the page
 * says so and where it is removed (the incident's NIBRS section, incident.clear), or that it no longer can be, on a
 * voided, deleted or archived incident (the classic page's still-cleared banner). The case carries the clearance only
 * for a reader who reads incidents (CaseIncidentClearanceDto); `incident` is the incident as the page read it.
 */
export function StillClearedWarning({
  detail,
  user,
  incident,
}: {
  detail: CaseDetail;
  user: CurrentUser;
  incident: (IncidentState & { id: string }) | undefined;
}) {
  const cleared = detail.incidentClearance;
  if (!cleared || !isOpenStatus(detail.summary.status)) return null;
  const date = cleared.date ? formatAgencyDate(cleared.date) : undefined;
  return (
    <section className={`${styles.banner} ${styles.bannerWarning}`} aria-label="Incident still cleared">
      <p>
        The incident is cleared exceptionally ({cleared.label ?? cleared.code}
        {date ? `, on ${date}` : ''}) while this case is open; reopening a case does not remove it.
      </p>
      {incident && !clearanceMayChange(incident) ? (
        <p>The incident is {endState(incident)}, so its clearance can no longer be changed.</p>
      ) : hasPermission(user, Permissions.incidentClear) ? (
        incident ? (
          <p>
            If it no longer holds, remove it in the{' '}
            <Link to="/incidents/$incidentId" params={{ incidentId: incident.id }} hash="sec-nibrs">
              incident's NIBRS section
            </Link>
            .
          </p>
        ) : (
          // The incident not read (yet): a holder is still told to remove it, never that someone else must.
          <p>If it no longer holds, remove it in the incident's NIBRS section.</p>
        )
      ) : (
        <p>A holder of the clearance permission can remove it in the incident's NIBRS section.</p>
      )}
    </section>
  );
}

/** What a request asked for, in words: "suspend this case: Leads exhausted". */
function asked(r: CaseClosureRequest) {
  return `${r.kind === 'Suspend' ? 'suspend' : 'close'} this case: ${r.dispositionLabel}`;
}

/**
 * The waiting request, or the latest one returned. A supervisor who may not decide this one is told why (separation
 * of duties, CaseDetails.razor): the screen's rule only explains; the server decides.
 */
export function ApprovalBanner({
  detail,
  settings,
  isSupervisor,
  userId,
  canClear = false,
  readsArrests = true,
}: SectionProps & {
  isSupervisor: boolean;
  /** incident.clear, which approving a request that clears the incident exceptionally needs. */
  canClear?: boolean;
  /** arrest.read, which approving a closure as "Cleared by arrest" needs. */
  readsArrests?: boolean;
}) {
  const approval = detail.approval;
  const pending = approval?.pending;
  if (pending) {
    const isPrimary = detail.summary.primaryInvestigatorUserId === userId;
    const asker = pending.requestedByUserId === userId;
    const blockedBy =
      isSupervisor && !approval.selfApprovalAllowed && (isPrimary || asker)
        ? isPrimary
          ? 'You work this case, so another supervisor approves it.'
          : 'You asked for this, so another supervisor approves it.'
        : isSupervisor && !readsArrests && pending.kind === 'Close' && pending.disposition === 'ClearedByArrest'
          ? // As the removed classic page said it (ApprovalNeedsArrests): the server refuses the approval.
            '"Cleared by arrest" depends on the incident\'s arrests, which you cannot see, so a supervisor who can see them approves it. You can return the request.'
          : undefined;
    return (
      <section className={`${styles.banner} ${styles.bannerInfo}`} aria-label="Waiting for approval">
        <p className={styles.strong}>
          {pending.requestedByName ?? 'Unknown user'} asked to {asked(pending)}
        </p>
        {pending.exceptionalClearanceLabel && (
          <p>
            Exceptional clearance: {pending.exceptionalClearanceLabel}
            {pending.exceptionalClearanceDate ? `, ${formatAgencyDate(pending.exceptionalClearanceDate)}` : ''}
          </p>
        )}
        {pending.exceptionalClearanceLabel &&
          isSupervisor &&
          (!canClear ? (
            <p>Approving it needs the clearance permission, which your role does not hold.</p>
          ) : (
            detail.incidentHidden && (
              // The approval clears the incident, which the server refuses a reader it is hidden from (caseActions).
              <p>
                Approving it clears the incident, which is restricted from you, so a supervisor who may see it approves
                it.
              </p>
            )
          ))}
        <p className={styles.muted}>{when(settings, pending.requestedAtUtc)} · waiting for a supervisor</p>
        <p className={styles.reason}>{pending.reason}</p>
        {blockedBy && <p>{blockedBy}</p>}
      </section>
    );
  }
  const returned = approval?.returned;
  if (!returned) return null;
  return (
    <section className={`${styles.banner} ${styles.bannerWarning}`} aria-label="Request returned">
      <p className={styles.strong}>
        {returned.decidedByName ?? 'A supervisor'} returned the request to{' '}
        {returned.kind === 'Suspend' ? 'suspend' : 'close'} ({returned.dispositionLabel})
      </p>
      {returned.decidedAtUtc && <p className={styles.muted}>{when(settings, returned.decidedAtUtc)}</p>}
      {returned.decisionNote && <p className={styles.reason}>{returned.decisionNote}</p>}
    </section>
  );
}

export function SolvabilitySection({ detail, settings, work }: SectionProps) {
  const sol = detail.solvability;
  const current = sol?.current;
  const below = detail.summary.belowScreeningThreshold === true;
  return (
    <Section
      id="solvability"
      title="Solvability"
      lead="Facts in the report that predict whether follow-up can identify an offender. The screener decides; the score only sorts the queue."
    >
      {!sol || !current ? (
        <p className={styles.muted}>Not recorded yet.</p>
      ) : (
        <>
          <p className={styles.scoreLine}>
            <span className={below ? styles.warn : styles.score}>
              {current.score} of {sol.maxScore}
              {sol.isWeighted ? ' points' : ''}
            </span>
            {sol.threshold > 0 && (
              <span className={below ? styles.warn : styles.muted}>
                {below ? 'Below' : 'At or above'} the agency's threshold of {sol.threshold}
              </span>
            )}
            <span className={styles.muted}>
              Recorded {day(settings, current.assessedOnUtc)} by {current.assessedByName ?? 'Unknown user'}
            </span>
          </p>
          <ul className={styles.factorList} aria-label="Solvability factors">
            {solvabilityFactors.map((f) => {
              const present = current.factors.includes(f.code);
              return (
                <li key={f.code} className={present ? styles.present : styles.absent}>
                  <span className={styles.factorMark}>{present ? 'Yes' : 'No'}</span> {f.label}
                </li>
              );
            })}
          </ul>
          {sol.earlier.length > 0 && (
            <details className={styles.details}>
              <summary>
                {sol.earlier.length} earlier {sol.earlier.length === 1 ? 'answer' : 'answers'}
              </summary>
              <ul>
                {sol.earlier.map((e) => (
                  <li key={e.id}>
                    {when(settings, e.assessedOnUtc)}, {e.assessedByName ?? 'Unknown user'}:{' '}
                    {e.factors.length === 0 ? 'none' : e.factors.map(factorLabel).join(', ')}
                  </li>
                ))}
              </ul>
            </details>
          )}
        </>
      )}
      {work && <SolvabilityEditor detail={detail} user={work.user} />}
    </Section>
  );
}

function TaskItem({
  task,
  detail,
  settings,
  userId,
  work,
  onDone,
}: SectionProps & { task: CaseTask; onDone: (message: string | undefined) => void }) {
  return (
    <li className={styles.item}>
      <p className={styles.itemTitle}>
        {task.typeLabel}
        {task.isOverdue ? (
          <span className={styles.flagDanger}>Overdue {ageText(task.daysOverdue)}</span>
        ) : (
          task.dueOn === detail.today && <span className={styles.flagWarning}>Due today</span>
        )}
      </p>
      <p className={styles.reason}>{task.instructions}</p>
      <p className={styles.muted}>
        For {task.assigneeUserId === userId ? 'you' : (task.assigneeName ?? 'Unknown user')} · due{' '}
        {formatAgencyDate(task.dueOn)} · assigned by {task.assignedByName ?? 'Unknown user'} on{' '}
        {day(settings, task.assignedOnUtc)}
      </p>
      {work && <TaskActions task={task} detail={detail} user={work.user} ctx={work.ctx} onDone={onDone} />}
    </li>
  );
}

export function TasksSection(props: SectionProps) {
  const { detail, settings } = props;
  const open = detail.tasks.filter((t) => t.status === 'Open');
  const finished = detail.tasks.filter((t) => t.status !== 'Open');
  const { view, setDone } = useDoneMessage();
  return (
    <Section
      id="tasks"
      title="Tasks"
      lead="Work still to be done, soonest due first. Completing a task logs it as activity."
    >
      {view}
      {open.length === 0 ? (
        <p className={styles.muted}>No open tasks.</p>
      ) : (
        <ul className={styles.items} aria-label="Open tasks">
          {open.map((t) => (
            <TaskItem key={t.id} task={t} {...props} onDone={setDone} />
          ))}
        </ul>
      )}
      {finished.length > 0 && (
        <details className={styles.details}>
          <summary>{finished.length} done or cancelled</summary>
          <ul className={styles.items} aria-label="Done or cancelled tasks">
            {finished.map((t) => (
              <li key={t.id} className={styles.item}>
                <p className={styles.itemTitle}>
                  {t.typeLabel}
                  <span className={styles.flagNeutral}>{t.status === 'Done' ? 'Done' : 'Cancelled'}</span>
                </p>
                <p className={styles.reason}>{t.instructions}</p>
                <p className={styles.muted}>
                  {t.status === 'Done'
                    ? `Done by ${t.completedByName ?? 'Unknown user'}${t.completedOnUtc ? ` on ${day(settings, t.completedOnUtc)}` : ''} (due ${formatAgencyDate(t.dueOn)}); see the activity log.`
                    : `Cancelled by ${t.cancelledByName ?? 'Unknown user'}${t.cancelledOnUtc ? ` on ${day(settings, t.cancelledOnUtc)}` : ''}: ${t.cancelReason ?? ''}`}
                </p>
              </li>
            ))}
          </ul>
        </details>
      )}
    </Section>
  );
}

/** Logged more than an hour after the work: the classic page then shows when it was logged too. */
const loggedLater = (a: CaseActivity) => Math.abs(utcInstant(a.loggedOnUtc) - utcInstant(a.performedOnUtc)) > 3_600_000;

export function ActivitySection({ detail, settings, work }: SectionProps) {
  return (
    <Section
      id="activity"
      title="Activity log"
      lead="The work done on the case, latest first. Mistaken entries are struck, never removed."
    >
      {detail.activities.length === 0 ? (
        <p className={styles.muted}>No activity logged yet.</p>
      ) : (
        <ol className={styles.items} aria-label="Activity entries">
          {detail.activities.map((a) => (
            <li key={a.id} className={styles.item}>
              <p className={styles.itemTitle}>
                {a.typeLabel}
                {a.isStruck && <span className={styles.flagNeutral}>Struck</span>}
              </p>
              <p className={`${styles.reason} ${a.isStruck ? styles.struckText : ''}`}>{a.summary}</p>
              {a.narrativeTitle && (
                <p className={styles.muted}>
                  Supplement: {a.narrativeTitle}
                  {a.narrativeRecordNumber ? ` (#${a.narrativeRecordNumber})` : ''}
                </p>
              )}
              <p className={styles.muted}>
                {when(settings, a.performedOnUtc)} · {a.performedByName ?? 'Unknown user'}
                {loggedLater(a) && ` · logged ${when(settings, a.loggedOnUtc)}`}
              </p>
              {a.isStruck && (
                <p className={styles.muted}>
                  Struck by {a.struckByName ?? 'Unknown user'}
                  {a.struckOnUtc ? ` on ${when(settings, a.struckOnUtc)}` : ''}: {a.strikeReason}
                </p>
              )}
              {work && <StrikeAction activity={a} detail={detail} user={work.user} ctx={work.ctx} />}
            </li>
          ))}
        </ol>
      )}
    </Section>
  );
}

const kindLabel: Record<string, string> = {
  Assignment: 'Assignment',
  Screening: 'Screening',
  Solvability: 'Solvability',
  Approval: 'Approval',
  Status: 'Status',
};

export function HistorySection({ detail, settings }: SectionProps) {
  return (
    <Section
      id="history"
      title="History"
      lead="Every assignment, status change, screening decision, approval request and solvability answer, newest first. Entries are never edited."
    >
      <ol className={styles.items} aria-label="History entries">
        {detail.history.map((h: CaseHistoryEntry, i) => (
          <li key={`${h.onUtc}-${i}`} className={styles.item}>
            <p className={styles.itemTitle}>
              <span className={styles.flagNeutral}>{kindLabel[h.kind] ?? h.kind}</span>
              {h.title}
            </p>
            {h.detail && <p className={styles.strong}>{h.detail}</p>}
            {h.reason && <p className={styles.reason}>{h.reason}</p>}
            <p className={styles.muted}>
              {when(settings, h.onUtc)} · {h.byName ?? 'Unknown user'}
            </p>
          </li>
        ))}
      </ol>
    </Section>
  );
}
