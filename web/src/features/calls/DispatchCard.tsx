// What dispatch has to do with a report, on the report's page (roadmap 1G.0 PR 8): the calls it was started from or linked
// to, and each suggestion accepted into it, with who accepted it, or that it was done by itself (D17), and who undid it (D15). Nothing shows for a report no
// other system had a part in. Read-only: undoing is done in Incoming review.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import type { AgencySettings } from '../../api/agency';
import { unlessDeleted } from '../../api/deletedRecords';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { ProblemMessage } from '../../components/ProblemMessage';
import { incidentSourcesQuery, type RecordSource } from '../incoming/api';
import { incidentKeys } from '../incidents/api';
import { callsOfIncidentQuery } from './api';
import { Facts } from './CallParts';
import { typeOf, whenOf, whereOf } from './display';
import styles from './calls.module.css';

const fieldLabels: Record<RecordSource['fields'][number], string> = {
  CallNumber: 'the call number',
  ReportedOn: 'when it was reported',
  Location: 'the place',
  // A part a later release wrote and this one cannot name.
  Unknown: 'another part of the report',
};

/** "the call number and the place" */
const listed = (words: string[]) =>
  words.length < 2 ? words.join('') : `${words.slice(0, -1).join(', ')} and ${words.at(-1)}`;

export const sourceText = (s: Pick<RecordSource, 'madeReport' | 'connectionName' | 'fields'>) =>
  s.madeReport
    ? `Started from a message of ${s.connectionName}`
    : `${s.connectionName} changed ${listed(s.fields.map((f) => fieldLabels[f])) || 'it'}`;

export function DispatchCard({ incidentId, settings }: { incidentId: string; settings: AgencySettings }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const enabled = unlessDeleted(queryClient, incidentKeys.detail(incidentId));
  const canSeeCalls = hasPermission(user, Permissions.callRead);
  const calls = useQuery({ ...callsOfIncidentQuery(incidentId), enabled: () => canSeeCalls && enabled() });
  const sources = useQuery({ ...incidentSourcesQuery(incidentId), enabled });
  const when = whenOf(settings);
  const error = calls.error ?? sources.error;
  const linked = calls.data?.items ?? [];
  const from = sources.data ?? [];
  if (!error && linked.length === 0 && from.length === 0) return null;
  return (
    <section className={styles.dispatch} aria-labelledby="dispatch-title">
      <h3 id="dispatch-title" className={styles.subTitle}>
        Dispatch
      </h3>
      {error && <ProblemMessage error={error} action="Could not load what came from dispatch" />}
      {linked.map((c) => (
        <div key={c.id} className={styles.linkedCall}>
          <p>
            <Link className="standaloneLink" to="/calls/$callId" params={{ callId: c.id }}>
              Call {c.callNumber}
            </Link>
          </p>
          <Facts
            facts={[
              ['Type', typeOf(c)],
              ['Address', whereOf(c)],
              ['Units', c.units],
              ['Received', when(c.callReceivedUtc)],
              ['Cleared', c.clearedUtc && when(c.clearedUtc)],
              ['Report number', c.dispatchReportNumber],
            ]}
          />
        </div>
      ))}
      {from.length > 0 && (
        <ul className={styles.sources}>
          {from.map((s) => (
            <li key={s.id}>
              <p>{sourceText(s)}.</p>
              <p className={styles.muted}>
                {s.acceptedBy
                  ? `Accepted by ${s.acceptedBy}`
                  : s.madeReport
                    ? `Draft started automatically${s.draftedFor ? ` for ${s.draftedFor}` : ''}`
                    : 'Changed automatically, with no one checking first'}
                , {when(s.acceptedUtc)}.
              </p>
              {s.undoneBy && s.undoneUtc ? (
                <p className={styles.muted}>
                  Undone by {s.undoneBy}, {when(s.undoneUtc)}.
                </p>
              ) : (
                hasPermission(user, Permissions.interfaceReview) && (
                  <Link className="standaloneLink" to="/incoming" search={{ view: 'Accepted', item: s.suggestionId }}>
                    {s.acceptedBy ? 'See what was accepted, or undo it' : 'See it in Incoming review, or undo it'}
                  </Link>
                )
              )}
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
