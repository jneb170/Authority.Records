// The agency's requirement of a second person for its interfaces, on the Interfaces page (roadmap 1G.0 PR 23, second part, automatic
// acceptance): switched on it takes two people to switch off again, since one alone could switch it off, turn something on and
// switch it back. Whoever may change the setting proposes it; another holder of interface.activate confirms.
import { useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import {
  confirmSecondPersonEnd,
  interfaceKeys,
  proposeSecondPersonEnd,
  secondPersonQuery,
  takeBackSecondPersonEnd,
  type SecondPerson,
} from './api';
import styles from './interfaces.module.css';

export function SecondPersonNote({ when }: { when: (utc: string) => string }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const { data, error } = useQuery(secondPersonQuery);
  const [asking, setAsking] = useState<'propose' | 'confirm'>();
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  const box = useRef<HTMLDivElement>(null);

  if (error && !data)
    return <ProblemMessage error={error} action="Could not load whether your agency requires a second person" />;
  if (!data || (!data.required && !notice)) return null;

  const mayActivate = hasPermission(user, Permissions.interfaceActivate);
  const mayPropose = mayActivate && hasPermission(user, Permissions.adminConfig);
  const waiting = data.endProposal;

  const send = async (request: () => Promise<SecondPerson>, done: string, action: string) => {
    setAsking(undefined);
    if (busy) return;
    setBusy(true);
    setNotice(undefined);
    setProblem(undefined);
    try {
      queryClient.setQueryData(interfaceKeys.secondPerson, await request());
      setNotice(done);
      // Each connection's page says whether one is required.
      void queryClient.invalidateQueries({ queryKey: ['interfaces', 'connection'] });
    } catch (refused) {
      setProblem({ error: refused, action });
      void queryClient.invalidateQueries({ queryKey: interfaceKeys.secondPerson });
    } finally {
      setBusy(false);
      focusAfterDialog(() => box.current);
    }
  };

  return (
    <div ref={box} tabIndex={-1} className={styles.below}>
      {problem && <ProblemMessage error={problem.error} action={problem.action} />}
      {notice && (
        <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} key={notice} />
      )}
      {data.required && !waiting && (
        <>
          <p className={styles.note}>
            Your agency requires a second person before a connection, a field matching, a rule or more automatic
            acceptance takes effect.
          </p>
          {mayPropose && (
            <Button isDisabled={busy} onPress={() => setAsking('propose')}>
              Propose to stop requiring one
            </Button>
          )}
        </>
      )}
      {data.required && waiting && (
        <StatusMessage
          kind="warning"
          title="Proposed: one person may put interface changes into effect again"
          actions={
            mayActivate ? (
              <>
                {!waiting.byMe && (
                  <Button variant="primary" isDisabled={busy} onPress={() => setAsking('confirm')}>
                    Confirm
                  </Button>
                )}
                <Button
                  isDisabled={busy}
                  onPress={() =>
                    void send(
                      takeBackSecondPersonEnd,
                      'The proposal is taken back. Your agency still requires a second person.',
                      'Could not take the proposal back',
                    )
                  }
                >
                  Take back
                </Button>
              </>
            ) : undefined
          }
        >
          <p>
            Proposed by <strong>{waiting.proposedBy}</strong> on {when(waiting.proposedAtUtc)}. Your agency still
            requires a second person until someone else confirms it. Unconfirmed, it lapses on {when(waiting.lapsesUtc)}
            .
          </p>
          {waiting.byMe && mayActivate && <p>You proposed it, so someone else confirms it.</p>}
        </StatusMessage>
      )}
      <ConfirmDialog
        isOpen={asking !== undefined}
        title={asking === 'confirm' ? 'Stop requiring a second person?' : 'Propose to stop requiring a second person?'}
        confirmLabel={asking === 'confirm' ? 'Stop requiring it' : 'Propose it'}
        cancelLabel="Keep requiring it"
        confirmVariant={asking === 'confirm' ? 'danger' : 'primary'}
        announceBody
        onCancel={() => setAsking(undefined)}
        onConfirm={() =>
          asking === 'confirm' && waiting
            ? void send(
                () => confirmSecondPersonEnd(waiting.proposedAtUtc),
                'Your agency no longer requires a second person for its interfaces.',
                'Could not confirm the proposal',
              )
            : void send(
                proposeSecondPersonEnd,
                'Proposed. It takes effect when someone else confirms it here.',
                'Could not propose it',
              )
        }
      >
        <p>
          One person could then turn on a connection, put a matching or a rule live, or accept more data automatically,
          with nobody else looking.
        </p>
        {asking === 'propose' && <p>Someone else who may turn connections on confirms it here, within 7 days.</p>}
      </ConfirmDialog>
    </div>
  );
}
