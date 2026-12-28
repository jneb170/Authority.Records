// "Sent to other systems" on the arrest, and the line above the review's Approve button (roadmap 1G.0 PR 14, flow C): that the arrest
// goes to the jail, what it still lacks, or why it is held back, by the rules the agency put live. Nothing shows where no
// rule is for the arrest. What it may not say is in arrestDestinations.ts.
import { useId } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowUpRight, Hourglass, ShieldOff } from 'lucide-react';
import { ProblemMessage } from '../../components/ProblemMessage';
import { arrestSendingQuery, unlessDeleted } from './api';
import { needsText, onApproval, type ArrestDestination, type ArrestSendingAnswer } from './arrestDestinations';
import styles from './ArrestSending.module.css';
import page from './arrests.module.css';

export function useArrestSending(arrestId: string) {
  const queryClient = useQueryClient();
  return useQuery({ ...arrestSendingQuery(arrestId), enabled: unlessDeleted(queryClient, arrestId) });
}

const icons = { Goes: ArrowUpRight, Waits: Hourglass, HeldBack: ShieldOff } as const;

export function ArrestSending({ arrestId }: { arrestId: string }) {
  const { data, error } = useArrestSending(arrestId);
  const headingId = useId();
  if (!error && !data?.destinations.length) return null;
  return (
    <section className={page.card} aria-labelledby={headingId}>
      <h2 id={headingId} className={page.cardTitle}>
        Sent to other systems
      </h2>
      {error && <ProblemMessage error={error} action="Could not load where this arrest is sent" />}
      {data && data.destinations.length > 0 && (
        <>
          <ul className={styles.list}>
            {data.destinations.map((d) => {
              const Icon = icons[d.answer];
              return (
                <li key={d.connectionId}>
                  <Icon aria-hidden="true" />
                  <div>
                    <p>
                      <Line destination={d} />
                    </p>
                    {d.stopped && d.answer !== 'HeldBack' && (
                      <p className={styles.stopped}>
                        Sending to {d.party} is stopped right now, so nothing reaches them from here. Tell them of the
                        arrest another way.
                      </p>
                    )}
                  </div>
                </li>
              );
            })}
          </ul>
          <p className={styles.note}>
            This says what the rules do with the arrest as it is now, not whether it has arrived.
          </p>
          <Why sending={data} />
        </>
      )}
    </section>
  );
}

function Line({ destination: d }: { destination: ArrestDestination }) {
  const party = <strong>{d.party}</strong>;
  switch (d.answer) {
    case 'Goes':
      return <>Goes to {party} when it is saved, and again when something in it changes.</>;
    case 'Waits':
      return (
        <>
          Goes to {party} once {needsText(d)}.
        </>
      );
    case 'HeldBack':
      return (
        <>
          Not sent to {party} as it is: {d.reasons.map((r) => r.label).join('; ')}.
        </>
      );
  }
}

/** The rule behind the line, and what the line does not tell. */
function Why({ sending }: { sending: ArrestSendingAnswer }) {
  return (
    <details className={styles.why}>
      <summary>Why?</summary>
      <p>
        Your agency’s rules for its connected systems say which arrests are sent, and when. A jail needs the person and
        the charges before a report is finished, so an arrest can go before it is approved.
      </p>
      <p>
        One that was saved before its rule was put live, or before the system was connected, goes only when something in
        it changes.
      </p>
      {sending.courtOrdersLeftOut && (
        <p>A court order can hold an arrest back without this saying so. That is the same on every arrest.</p>
      )}
    </details>
  );
}

/** Above the review's buttons: what the approval sends, and to whom. */
export function SentOnApproval({ sending }: { sending: ArrestSendingAnswer | undefined }) {
  const destinations = onApproval(sending);
  if (!sending || destinations.length === 0) return null;
  return (
    <div className={styles.onApproval}>
      {destinations.map((d) => {
        const others = needsText(d, 'Approval');
        return (
          <p key={d.connectionId}>
            On approval, this arrest is sent to <strong>{d.party}</strong>
            {others && `, once ${others} too`}.{d.stopped && ` Sending to them is stopped right now.`}
          </p>
        );
      })}
      <Why sending={sending} />
    </div>
  );
}
