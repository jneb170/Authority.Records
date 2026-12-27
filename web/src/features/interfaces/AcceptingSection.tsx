// "Accept incoming data automatically", on the connection's own page (roadmap 1G.0, D17): whether what the connection brings waits in
// Incoming review for a person, or goes into reports by itself where it can do so cleanly. Off unless someone who may turn
// connections on ticks it. Ticking it asks first, since nobody then looks before a report changes; clearing it does not.
import { useState } from 'react';
import { Link } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { CheckboxField } from '../../components/fields';
import type { Connection } from './api';
import styles from './interfaces.module.css';

export function AcceptingSection({
  connection,
  isBusy,
  onChange,
}: {
  connection: Connection;
  /** While a change of the connection is on its way. */
  isBusy: boolean;
  /** Saves the choice at the version it was made on. */
  onChange: (on: boolean, version: number) => void;
}) {
  const user = useCurrentUser();
  // The version the question was opened on: a change made meanwhile is refused, not confirmed unseen.
  const [asking, setAsking] = useState<number>();
  const on = connection.acceptsAutomatically;
  const canChange = hasPermission(user, Permissions.interfaceActivate);
  // The server refuses it too (D35): a second person is to put it live, so it is paused first.
  const pauseFirst = !on && connection.secondPersonRequired && connection.status === 'Live';
  return (
    <section aria-labelledby="accepting-title" className={styles.section}>
      <h2 id="accepting-title">Incoming data</h2>
      {canChange ? (
        <CheckboxField
          label="Accept incoming data automatically"
          description={
            pauseFirst
              ? 'Your agency requires a second person to put a change live. Pause the connection to turn this on, then have someone else turn the connection on again.'
              : on
                ? 'Calls that need a report start a draft, and dispatch’s corrections go into the report, with no one checking first.'
                : 'Now a person accepts or rejects each correction in Incoming review, and each new report unless your agency has drafts started from its calls.'
          }
          isSelected={on}
          isDisabled={isBusy || pauseFirst}
          onChange={(next) => (next ? setAsking(connection.version) : onChange(false, connection.version))}
        />
      ) : (
        <p>
          {on
            ? 'Accepted automatically: calls that need a report start a draft, and dispatch’s corrections go into the report.'
            : 'A person accepts or rejects each correction in Incoming review, and each new report unless the agency has drafts started from its calls.'}
        </p>
      )}
      {on && (
        <p className={styles.note}>
          What cannot be accepted cleanly still waits for a person: a corrected address, a call with no officer matched
          here, or a report that is being edited, in review, approved or closed, or where a person turned down or
          changed back an earlier correction.{' '}
          {hasPermission(user, Permissions.interfaceReview) && (
            <Link to="/incoming" search={{}}>
              Open Incoming review
            </Link>
          )}
        </p>
      )}
      <ConfirmDialog
        isOpen={asking !== undefined}
        title={`Accept what ${connection.name} brings automatically?`}
        confirmLabel="Accept automatically"
        cancelLabel="Keep a person checking"
        confirmVariant="primary"
        announceBody
        onCancel={() => setAsking(undefined)}
        onConfirm={() => {
          if (asking !== undefined) onChange(true, asking);
          setAsking(undefined);
        }}
      >
        <p>
          From then on a call that needs a report starts a draft for the first officer dispatch lists, and a corrected
          call number or time goes into its report. No one checks them first. No report is approved by this.
        </p>
        <p>
          What cannot be accepted cleanly waits in Incoming review. What is there now stays until a person answers it or
          dispatch sends something new about the call. Each automatic change is logged and can be undone.
        </p>
      </ConfirmDialog>
    </section>
  );
}
