// One call for service (roadmap 1G.0 PR 8; GET /api/v1/calls/{id}): dispatch's values as sent, its times, the reports
// started from it, and a report started from it. Read-only: a newer message from dispatch replaces it. The caller and the
// remarks show only here, only to call.remarks, and only when asked for, because each reading is recorded (D11).
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Eye, EyeOff, FilePlus2 } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusBadge } from '../../components/StatusBadge';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';
import { callQuery, callRemarksQuery, type Call } from './api';
import { CallFacts, CallTimes, Facts } from './CallParts';
import { typeOf, whenOf, type AgencyTimes } from './display';
import { ReportsToLink } from './LinkReport';
import styles from './calls.module.css';

export function CallScreen({ callId }: { callId: string }) {
  const call = useQuery(callQuery(callId));
  const { data: settings, error: settingsError } = useAgencySettings();

  // A call read again may be one the user no longer sees (a report started from it that they may not read): it goes.
  if (isProblem(call.error, ProblemCodes.notFound)) return <CallNotFound />;
  if (call.data && settings) return <CallPage call={call.data} settings={settings} />;
  if (call.error) return <ProblemMessage error={call.error} action="Could not load the call" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  return <p role="status">Loading the call…</p>;
}

export function CallNotFound() {
  useEffect(() => {
    document.title = 'Call not found — Authority Records';
  }, []);
  return (
    <>
      <PageHeader eyebrow="Dispatch" title="Call not found" meta="There is no call at this address that you may see" />
      <OtherAgencyHint />
      <Link className="standaloneLink" to="/calls" search={{}}>
        Back to the calls
      </Link>
    </>
  );
}

function CallPage({ call, settings }: { call: Call; settings: AgencyTimes }) {
  const user = useCurrentUser();
  const canWrite = hasPermission(user, Permissions.incidentWrite);
  const when = whenOf(settings);
  useEffect(() => {
    document.title = `Call ${call.callNumber} — Authority Records`;
  }, [call.callNumber]);

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <Link to="/calls" search={{}}>
          Calls
        </Link>
      </nav>
      <PageHeader
        eyebrow="Call for service"
        title={
          <>
            Call <span className={styles.mono}>{call.callNumber}</span>
          </>
        }
        meta={`${typeOf(call)}, received ${when(call.callReceivedUtc)}`}
        actions={
          canWrite && (
            <Link className={styles.primaryLink} to="/incidents/start" search={{ call: call.id }}>
              <FilePlus2 aria-hidden="true" />
              {call.reports.length > 0 ? 'Start another report' : 'Start a report'}
            </Link>
          )
        }
      />
      <p className={styles.note}>
        This is dispatch’s record, as {call.connectionName} last sent it on {when(call.lastChangedUtc)}. It is corrected
        in dispatch, not here.
      </p>
      <div className={styles.layout}>
        <div className={styles.column}>
          <Card id="call-facts" title="What dispatch sent">
            <CallFacts call={call} />
          </Card>
          {(call.hasCaller || call.hasRemarks) && <RemarksCard call={call} />}
          <Card id="call-reports" title="Reports">
            {call.reports.length === 0 ? (
              <p className={styles.muted}>No report was started from this call.</p>
            ) : (
              <ul className={styles.reports}>
                {call.reports.map((r) => (
                  <li key={r.incidentId}>
                    <Link to="/incidents/$incidentId" params={{ incidentId: r.incidentId }} search={{}}>
                      Incident {r.incidentNum || `ID ${r.recordNumber}`}
                    </Link>{' '}
                    <StatusBadge status={r.status} />
                    <span className={styles.muted}>
                      {r.linkedBy
                        ? `Linked ${when(r.linkedUtc)} by ${r.linkedBy}`
                        : `Draft started automatically ${when(r.linkedUtc)}`}
                    </span>
                  </li>
                ))}
              </ul>
            )}
            {canWrite && hasPermission(user, Permissions.incidentRead) && (
              <ReportsToLink
                callId={call.id}
                callNumber={call.callNumber}
                linked={call.reports.map((r) => r.incidentId)}
              />
            )}
          </Card>
        </div>
        <Card id="call-times" title="Times">
          <CallTimes call={call} settings={settings} />
        </Card>
      </div>
    </>
  );
}

function Card({ id, title, children }: { id: string; title: string; children: ReactNode }) {
  return (
    <section className={styles.card} aria-labelledby={id}>
      <h2 id={id} className={styles.cardTitle}>
        {title}
      </h2>
      {children}
    </section>
  );
}

/** The caller and the remarks, behind a button: opening them is a reading of its own in the audit log. */
function RemarksCard({ call }: { call: Call }) {
  const user = useCurrentUser();
  const mayRead = hasPermission(user, Permissions.callRemarks);
  const [open, setOpen] = useState(false);
  const what = call.hasCaller ? (call.hasRemarks ? 'caller and remarks' : 'caller') : 'remarks';

  return (
    <Card id="call-remarks" title="Caller and remarks">
      {!mayRead ? (
        <p className={styles.muted}>Dispatch sent the {what}. Your role does not show them.</p>
      ) : (
        <>
          <p className={styles.note}>
            Each time they are opened is recorded. They can hold a caller’s identity and criminal history results, so do
            not copy them into a report.
          </p>
          <Button onPress={() => setOpen(!open)} aria-expanded={open}>
            {open ? <EyeOff aria-hidden="true" /> : <Eye aria-hidden="true" />}
            {open ? 'Hide' : 'Show'} the {what}
          </Button>
          {open && <Remarks callId={call.id} what={what} />}
        </>
      )}
    </Card>
  );
}

/** Mounted only while they are open, so what was read is dropped when they are hidden and the next look reads again. */
function Remarks({ callId, what }: { callId: string; what: string }) {
  const { data, error } = useQuery(callRemarksQuery(callId));
  const shown = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (data) shown.current?.focus();
  }, [data]);
  if (error) return <ProblemMessage error={error} action={`Could not open the ${what}`} />;
  if (!data) return <p role="status">Opening the {what}…</p>;
  return (
    <div ref={shown} tabIndex={-1} className={styles.remarks}>
      <Facts
        facts={[
          ['Caller', data.callerName],
          ['Caller’s phone', data.callerPhone],
          ['Caller’s address', data.callerAddress],
          ['Remarks', data.remarks && <span className={styles.remarksText}>{data.remarks}</span>],
        ]}
      />
    </div>
  );
}
