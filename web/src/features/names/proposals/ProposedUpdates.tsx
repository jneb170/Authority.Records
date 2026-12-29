// The proposed updates waiting on a name (classic retirement B8b), as the Blazor name page's "Proposed update" cards:
// details another entry held for this person when automatic linking opened this record instead of a new one. Each
// shows what the record holds now beside what was entered. "Copy into the record" takes the name's lock and puts the
// details in the form (NameScreen), where the user checks and saves them: the proposal is marked applied by that save.
// "Dismiss" closes it, after a question, and changes nothing. Both need name.write; anyone who may read the name sees
// them. A merged-away name shows none (the server shows them on the name it was merged into).
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ClipboardCopy } from 'lucide-react';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { ConfirmDialog } from '../../../components/ConfirmDialog';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { displayNamesQuery, NamePicklists, type Name } from '../api';
import { usePicklistLabels } from '../picklists';
import { proposalPicklistIds, proposalRows } from './proposalValues';
import { nameProposalsKey, nameProposalsQuery, resolveProposal, type NameProposedUpdate } from './proposalsApi';
import styles from '../names.module.css';

export function ProposedUpdates({
  name,
  canWrite,
  saving,
  applyingId,
  onCopy,
  when,
}: {
  name: Name;
  /** May copy and dismiss: name.write, the name not merged away, no refused stale save on screen. */
  canWrite: boolean;
  /** A save of the record is under way: nothing is copied meanwhile, since that save neither carries nor keeps it. */
  saving: boolean;
  /** The proposal copied into the form and waiting for the save, if any. */
  applyingId: string | undefined;
  /** Takes the lock if needed and puts the proposal's details in the form; false when the lock was not got. */
  onCopy: (proposal: NameProposedUpdate) => Promise<boolean>;
  /** A UTC instant in the agency's zone and clock. */
  when: (utc: string) => string;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const { data: proposals, error } = useQuery(nameProposalsQuery(name.id));
  const [confirming, setConfirming] = useState<NameProposedUpdate>();
  // The proposal being dismissed: its buttons wait for the answer, so it is not sent twice.
  const [dismissing, setDismissing] = useState<string>();
  const [dismissError, setDismissError] = useState<unknown>();
  const [dismissed, setDismissed] = useState(false);
  // The proposal whose copy is under way (the lock, then the record read again): no copy starts meanwhile.
  const [copying, setCopying] = useState<string>();
  const noticeRef = useRef<HTMLDivElement>(null);
  // Focus goes to what replaced the button pressed: the copied note, or the notice once the dismissed one has gone.
  const focusCopied = useRef<string>(undefined);
  useEffect(() => {
    if (applyingId && focusCopied.current === applyingId) {
      focusCopied.current = undefined;
      document.getElementById(copiedId(applyingId))?.focus();
    }
  }, [applyingId]);
  useEffect(() => {
    if (dismissed || dismissError !== undefined) noticeRef.current?.focus();
  }, [dismissed, dismissError]);

  const label = usePicklistLabels([
    { type: NamePicklists.suffix, id: name.suffixId },
    { type: NamePicklists.sex, id: name.sexId },
    { type: NamePicklists.race, id: name.raceId },
    { type: NamePicklists.ethnicity, id: name.ethnicityId },
    { type: NamePicklists.hairColor, id: name.hairColorId },
    { type: NamePicklists.eyeColor, id: name.eyeColorId },
    { type: NamePicklists.skinTone, id: name.skinToneId },
    { type: NamePicklists.state, id: name.driversLicenseStateId },
    ...(proposals ?? []).flatMap((p) => proposalPicklistIds(p.values)),
  ]);
  // Who entered each, where the user may read display names (records.read), as the record card says who created it.
  const proposerIds = hasPermission(user, Permissions.recordsRead)
    ? [...new Set((proposals ?? []).map((p) => p.proposedByUserId).filter((id): id is string => Boolean(id)))].sort()
    : [];
  const { data: proposers } = useQuery(displayNamesQuery(proposerIds));

  const dismiss = async (proposal: NameProposedUpdate) => {
    setConfirming(undefined);
    setDismissing(proposal.id);
    setDismissError(undefined);
    setDismissed(false);
    try {
      await resolveProposal(proposal.id, false);
      await queryClient.invalidateQueries({ queryKey: nameProposalsKey(name.id) });
      setDismissed(true);
    } catch (e) {
      setDismissError(e);
      // Closed meanwhile (dismissed or applied elsewhere): the list shows what is still waiting.
      void queryClient.invalidateQueries({ queryKey: nameProposalsKey(name.id) });
    } finally {
      setDismissing(undefined);
    }
  };

  const list = proposals ?? [];
  const notice = dismissed || dismissError !== undefined;
  if (error) return <ProblemMessage error={error} action="Could not load the proposed updates for this name" />;
  if (list.length === 0 && !notice) return null;
  const confirmingIndex = confirming ? list.findIndex((p) => p.id === confirming.id) : -1;

  return (
    <section className={styles.card} aria-labelledby="name-proposals">
      <h2 id="name-proposals" tabIndex={-1} className={styles.cardTitle}>
        Proposed updates
      </h2>
      <div ref={noticeRef} tabIndex={-1}>
        {dismissed && (
          <StatusMessage kind="success" dismissible onDismiss={() => setDismissed(false)}>
            Proposed update dismissed. The record was not changed.
          </StatusMessage>
        )}
        {dismissError !== undefined && (
          <ProblemMessage
            error={dismissError}
            action="Could not dismiss the proposed update"
            onDismiss={() => setDismissError(undefined)}
          />
        )}
      </div>
      {list.length === 0 && <p className={styles.muted}>No proposed updates are waiting.</p>}
      {list.map((proposal, index) => {
        const who = proposal.proposedByUserId ? proposers?.[proposal.proposedByUserId] : undefined;
        const rows = proposalRows(proposal.values, name, label);
        const headingId = `proposal-${proposal.id}`;
        return (
          <article key={proposal.id} className={styles.proposal} aria-labelledby={headingId}>
            {/* Numbered when there are several: two entered in the same minute by the same user would read alike. */}
            <h3 id={headingId} className={styles.proposalTitle}>
              {list.length > 1 ? `Update ${index + 1} of ${list.length}: entered ` : 'Entered '}
              {when(proposal.proposedAtUtc)}
              {who && ` by ${who}`}
            </h3>
            <p className={styles.muted}>
              {proposal.source === 'AutoLink'
                ? 'Someone entered this person as a new name, and automatic linking opened this record instead because the FBI number matched. These details were entered but are not on this record. Nothing has been changed: copy them into the record to check and save them, or dismiss them.'
                : 'These details were entered for this person but are not on this record. Nothing has been changed: copy them into the record to check and save them, or dismiss them.'}
            </p>
            {/* A long value wraps; what still does not fit scrolls inside its own region, which takes the focus so a
                keyboard can scroll it. */}
            <div
              className={styles.tableScroll}
              role="region"
              // Each proposal's own name, by its place in the list, so two regions never share one.
              aria-label={`Details of proposed update ${index + 1}`}
              // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrollable region must be focusable (WCAG 2.1.1)
              tabIndex={0}
            >
              <table className={`${styles.scanTable} ${styles.proposalTable}`}>
                <caption className="sr-only">Details proposed for this record</caption>
                <thead>
                  <tr>
                    <th scope="col">Detail</th>
                    <th scope="col">On this record</th>
                    <th scope="col">Entered</th>
                  </tr>
                </thead>
                <tbody>
                  {rows.map((row) => (
                    <tr key={row.label}>
                      <th scope="row">{row.label}</th>
                      <td className={row.current === undefined ? styles.empty : undefined}>{row.current ?? 'None'}</td>
                      <td className={styles.proposedValue}>{row.proposed}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            {canWrite &&
              (applyingId !== undefined && applyingId !== proposal.id ? (
                // One at a time: the save marks only the copied one applied, so another waits for that save.
                <p className={styles.muted}>
                  One at a time: this one can be copied in once the record is saved, or its changes are let go.
                </p>
              ) : applyingId === proposal.id ? (
                <p id={copiedId(proposal.id)} tabIndex={-1} className={styles.proposalCopied} role="status">
                  Copied into the form. Check the details and save the record to apply them; releasing the record
                  without saving leaves this update waiting.
                </p>
              ) : (
                <div className={styles.formActions}>
                  <Button
                    variant="primary"
                    isDisabled={saving || copying !== undefined || dismissing === proposal.id}
                    onPress={() => {
                      focusCopied.current = proposal.id;
                      setCopying(proposal.id);
                      void onCopy(proposal)
                        .catch(() => false)
                        .then((copied) => {
                          if (!copied && focusCopied.current === proposal.id) focusCopied.current = undefined;
                        })
                        .finally(() => setCopying(undefined));
                    }}
                  >
                    <ClipboardCopy aria-hidden="true" />
                    Copy into the record
                  </Button>
                  <Button
                    isDisabled={copying === proposal.id || dismissing === proposal.id}
                    onPress={() => setConfirming(proposal)}
                  >
                    {dismissing === proposal.id ? 'Dismissing…' : 'Dismiss'}
                  </Button>
                </div>
              ))}
          </article>
        );
      })}
      <ConfirmDialog
        isOpen={confirming !== undefined}
        // Named by its number when there are several, as its heading is.
        title={
          list.length > 1 && confirmingIndex >= 0
            ? `Dismiss update ${confirmingIndex + 1} of ${list.length}?`
            : 'Dismiss these details?'
        }
        confirmLabel="Dismiss"
        cancelLabel="Keep"
        onCancel={() => setConfirming(undefined)}
        onConfirm={() => {
          if (confirming) void dismiss(confirming);
        }}
      >
        They will not be added to the record, and the proposal is closed. The record is not changed.
      </ConfirmDialog>
    </section>
  );
}

const copiedId = (proposalId: string) => `proposal-${proposalId}-copied`;
