// The proposals to dispose of expired contacts, and the agency's record of those carried out (roadmap 1.17 PRs 6b and 8b, D20). A
// proposal is confirmed by somebody else, unless the agency lets one person do both, and only while its confirmer finds every
// contact on their own queue; it can always be withdrawn. Confirming removes for good what the contacts say of anybody, so it is
// asked again in words that say what goes.
import { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import type { AgencySettings } from '../../api/agency';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { focusIfDialogLostIt } from '../../components/focusAfterDialog';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { contactsChanged, disposalsQuery, retentionCalls, type Disposal, type DisposalView } from './api';
import { contactsText, numbersText } from './labels';
import styles from './field-contacts.module.css';

/** A step the server refused, and what it was. */
export interface DisposalProblem {
  action: string;
  error: unknown;
}

export function Disposals({
  view,
  page,
  size,
  settings,
  onDone,
  onProblem,
  onPageChange,
  onPageSizeChange,
}: {
  view: DisposalView;
  page: number;
  size: number;
  settings: AgencySettings;
  /** Says what was done, above the tabs; nothing while a step is out. */
  onDone: (text: string | undefined) => void;
  /** Says what was refused, in the same place, also when this tab was left meanwhile. */
  onProblem: (problem: DisposalProblem | undefined) => void;
  onPageChange: (page: number) => void;
  onPageSizeChange: (size: number) => void;
}) {
  const queryClient = useQueryClient();
  const { data, error } = useQuery(disposalsQuery(view, page, size));
  const [asking, setAsking] = useState<{ step: 'confirm' | 'withdraw'; disposal: Disposal }>();
  const [busy, setBusy] = useState(false);
  const clock = (at: string) => formatInstant(utcInstant(at), settings.timeZoneId, settings.timeDisplayFormat);

  const run = async (act: () => Promise<unknown>, said: string, action: string) => {
    setBusy(true);
    onProblem(undefined);
    onDone(undefined);
    try {
      await act();
      onDone(said);
    } catch (e) {
      onProblem({ action, error: e });
    } finally {
      // Read again after a refusal too: somebody may have decided on it, or something keeps one of its contacts now.
      await contactsChanged(queryClient);
      setBusy(false);
      // The proposal, and the button that had the focus, may be gone.
      focusIfDialogLostIt(() => document.querySelector<HTMLElement>('[role="tab"][aria-selected="true"]'));
    }
  };
  const decide = () => {
    if (!asking) return;
    const { step, disposal } = asking;
    setAsking(undefined);
    if (step === 'confirm')
      void run(
        () => retentionCalls.confirm(disposal.id, disposal.version),
        `${contactsText(disposal.contactCount)} disposed of.`,
        'Nothing was disposed of',
      );
    else
      void run(
        () => retentionCalls.withdraw(disposal.id),
        'The proposal is withdrawn. Those of its contacts that nothing keeps can be proposed again.',
        'Could not withdraw the proposal',
      );
  };
  const isOpen = view === 'Open';
  const asked = asking?.disposal;

  return (
    <div className={styles.tabBody}>
      {error ? (
        <ProblemMessage
          error={error}
          action={isOpen ? 'Could not load the proposals' : 'Could not load what was disposed of'}
        />
      ) : !data ? (
        <p aria-busy="true">Loading…</p>
      ) : data.items.length === 0 ? (
        <p className={styles.note}>
          {isOpen ? 'No proposal waits to be decided on.' : 'No field contact has been disposed of.'}
        </p>
      ) : (
        <>
          <ul className={styles.disposals} aria-label={isOpen ? 'Proposals' : 'Disposals'}>
            {data.items.map((d) => (
              <DisposalCard key={d.id} disposal={d} clock={clock} isOpen={isOpen} busy={busy} onAsk={setAsking} />
            ))}
          </ul>
          <Pager
            label={isOpen ? 'Pages of proposals' : 'Pages of disposals'}
            page={data.pageNumber}
            pageSize={data.pageSize}
            totalCount={data.totalCount}
            onPageChange={onPageChange}
            onPageSizeChange={onPageSizeChange}
          />
        </>
      )}
      <ConfirmDialog
        isOpen={asking?.step === 'confirm'}
        title={asked ? `Dispose of ${contactsText(asked.contactCount)}?` : ''}
        confirmLabel={asked ? `Dispose of ${contactsText(asked.contactCount)}` : ''}
        announceBody
        onCancel={() => setAsking(undefined)}
        onConfirm={decide}
      >
        {asked && (
          <>
            <p>This cannot be undone.</p>
            <p>
              Who and what is on {numbersText(asked.contacts)}, where and at what time, and everything written about it
              are removed for good, from the entries of the audit log too. Backups made before it, exported files and
              prints are not reached.
            </p>
            <p>
              What stays: the number, agency and unit, the day, kind, reason and status, the officer and who entered it,
              the coded actions and answers that are counted, this proposal with its reason, and in the audit log who
              looked and when.
            </p>
          </>
        )}
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={asking?.step === 'withdraw'}
        title="Withdraw this proposal?"
        confirmLabel="Withdraw the proposal"
        onCancel={() => setAsking(undefined)}
        onConfirm={decide}
      >
        {asked && (
          <>
            Nothing is removed. Those of {numbersText(asked.contacts)} that nothing keeps can be proposed again, and the
            reason is not kept.
          </>
        )}
      </ConfirmDialog>
    </div>
  );
}

function DisposalCard({
  disposal: d,
  clock,
  isOpen,
  busy,
  onAsk,
}: {
  disposal: Disposal;
  clock: (at: string) => string;
  isOpen: boolean;
  busy: boolean;
  onAsk: (ask: { step: 'confirm' | 'withdraw'; disposal: Disposal }) => void;
}) {
  const by = (who: string | null | undefined) => (who ? ` by ${who}` : '');
  const notOnQueue = d.notOnQueueCount ?? 0;
  const title = `${contactsText(d.contactCount)}, schedule item ${d.scheduleItem}`;
  return (
    <li className={styles.card}>
      <h2 className={styles.disposalTitle}>{title}</h2>
      <ul className={styles.numbers} aria-label="Contacts">
        {d.contacts.map((c) => (
          <li key={c.recordNumber}>
            {isOpen && c.id ? (
              <Link className="standaloneLink" to="/field-contacts/retention/$contactId" params={{ contactId: c.id }}>
                #{c.recordNumber}
              </Link>
            ) : (
              `#${c.recordNumber}`
            )}
          </li>
        ))}
      </ul>
      <p className={d.reasonWithheld ? styles.muted : styles.prose}>
        {d.reasonWithheld ? 'The reason is not shown to you.' : d.reason}
      </p>
      <p className={styles.muted}>
        Proposed {clock(d.proposedAtUtc)}
        {by(d.proposedBy)}
        {d.confirmedAtUtc && `, confirmed ${clock(d.confirmedAtUtc)}${by(d.confirmedBy)}`}
      </p>
      {isOpen && notOnQueue > 0 && (
        <p className={styles.kept}>
          {notOnQueue === 1 ? 'One of its contacts is' : `${notOnQueue} of its contacts are`} not on your queue now, so
          you can’t confirm it. Somebody who finds them all on theirs may. Otherwise withdraw it and propose the others
          again.
        </p>
      )}
      {isOpen && d.needsAnotherUser && <p className={styles.kept}>Somebody else has to confirm it: you proposed it.</p>}
      {isOpen && (
        <div className={styles.actions}>
          {d.canConfirm && (
            <Button variant="danger" isDisabled={busy} onPress={() => onAsk({ step: 'confirm', disposal: d })}>
              Confirm the disposal…<span className="sr-only"> {numbersText(d.contacts)}</span>
            </Button>
          )}
          <Button isDisabled={busy} onPress={() => onAsk({ step: 'withdraw', disposal: d })}>
            Withdraw…<span className="sr-only"> {numbersText(d.contacts)}</span>
          </Button>
        </div>
      )}
    </li>
  );
}
