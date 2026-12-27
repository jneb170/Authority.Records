// The header's agency (classic B0, D16): its name for a user of one agency; for a user of several, a select labelled
// "Agency" that moves the session to another of them after a confirmation (auth/activeAgency.ts). Disabled, with the
// reason beside it, while this tab is editing under a record lock or holds typed input, or shows something only once (a
// temporary password). The server decides which
// agencies are offered (/auth/me's `agencies`) and refuses any other with one 404 for every reason (D7).
import { useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { ApiProblem, ProblemCodes } from '../api/problems';
import { agenciesOf, switchAgency, useHoldsShownOnce, useTabEditing, type EditingReason } from '../auth/activeAgency';
import type { CurrentUser } from '../auth/session';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { ProblemMessage } from '../components/ProblemMessage';
import { SelectField } from '../components/fields';
import { StatusMessage } from '../components/StatusMessage';
import { frameStyles } from './AppFrame';
import styles from './AgencySwitcher.module.css';

type AgencyChoice = CurrentUser['agencies'][number];

const reasons: Record<NonNullable<EditingReason>, string> = {
  lock: 'Save or release the record you are editing to switch.',
  unsaved: 'Save or discard what you have typed to switch.',
};

export function AgencySwitcher({ user }: { user: CurrentUser }) {
  if (agenciesOf(user).length < 2) {
    return (
      <div className={frameStyles.agency}>
        <span className={frameStyles.agencyLabel}>Agency</span>
        <span className={frameStyles.agencyName}>{user.agencyName ?? 'No agency'}</span>
      </div>
    );
  }
  return <AgencySelect user={user} />;
}

function AgencySelect({ user }: { user: CurrentUser }) {
  const queryClient = useQueryClient();
  const editing = useTabEditing();
  const holds = useHoldsShownOnce();
  const [target, setTarget] = useState<AgencyChoice>();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();

  const choose = (id: string) => {
    if (id === user.agencyId) return;
    setProblem(undefined);
    setTarget(user.agencies.find((a) => a.id === id));
  };

  const confirm = async () => {
    if (!target || busy) return;
    setBusy(true);
    setProblem(undefined);
    try {
      // On success the page loads afresh in the new agency, so nothing here is left to update.
      await switchAgency(queryClient, target.id);
    } catch (error) {
      setProblem(error);
      setBusy(false);
    }
  };

  const reason = editing
    ? reasons[editing]
    : holds
      ? 'This page shows something only once. Finish with it, or leave the page, to switch.'
      : undefined;
  return (
    <div className={`${frameStyles.agency} ${styles.switcher}`}>
      <SelectField
        // React Aria links a description to the control only if it is there when the field mounts: a new field for each
        // reason, so the reason is announced with the select.
        key={reason ?? 'enabled'}
        label="Agency"
        className={styles.select}
        options={user.agencies.map((a) => ({ id: a.id, label: a.name }))}
        selectedKey={user.agencyId ?? undefined}
        isDisabled={reason !== undefined || busy}
        description={reason}
        onSelectionChange={choose}
      />
      <ConfirmDialog
        isOpen={target !== undefined}
        title={`Switch to ${target?.name ?? 'another agency'}?`}
        confirmLabel={busy ? 'Switching…' : 'Switch agency'}
        onCancel={() => {
          if (!busy) setTarget(undefined);
        }}
        onConfirm={() => void confirm()}
      >
        <p>
          The app starts again in {target?.name}, on your starting screen. The pages open in your other tabs follow it,
          and a tab with unsaved work asks you what to do with it. Records you have locked stay locked to you.
        </p>
        {problem !== undefined && <SwitchProblem error={problem} name={target?.name} />}
      </ConfirmDialog>
    </div>
  );
}

/** A refused switch: nothing changed, here or on the server. */
export function SwitchProblem({ error, name }: { error: unknown; name: string | undefined }) {
  if (error instanceof ApiProblem && error.code === ProblemCodes.notFound) {
    return (
      <StatusMessage kind="error" title="Could not switch agency">
        You cannot work in {name ?? 'that agency'} now, so nothing changed. Your administrator decides which agencies
        you work in.
      </StatusMessage>
    );
  }
  if (!(error instanceof ApiProblem) && error instanceof Error && error.name === 'EditingInProgress') {
    return (
      <StatusMessage kind="error" title="Could not switch agency">
        {error.message}
      </StatusMessage>
    );
  }
  return <ProblemMessage error={error} action="Could not switch agency" />;
}
