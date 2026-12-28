// One line of what was sent, beside the list (roadmap 1G.0 PR 14): what became of the record, to whom, which message and which fields; behind a
// button what the message said, each opening of which is recorded; and "Send again". That names one record, and whoever names one and then finds no
// line of it learns that it was held back, so it is offered only to who both carries court orders out and reads the register of
// them, beside interface.replay (the owner's ruling of 23 December 2026). Its answer is the same whatever becomes of the record.
// A monthly report to the state (PR 16) went by a person's hand: its line says what was recorded of it, and how many reports it holds only to
// who may open the submission.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Eye, EyeOff, RotateCcw, X } from 'lucide-react';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { ModalOverlay } from '../../layout/actionSlot';
import { formatDate } from '../admin/dates';
import { deliveriesChanged, deliveriesQuery } from './deliveries';
import {
  outcomeText,
  recordAgainText,
  recordAgainTitle,
  sendRecordAgain,
  sentContentQuery,
  whyNotSentAgain,
  type LedgerLine,
  type LineStateReport,
  type SentContent,
} from './ledger';
import { LedgerOutcomeMark, LineRecord } from './LedgerParts';
import { Facts } from './MessageParts';
import { count } from './messages';
import styles from './messages.module.css';
import { Dd } from '../../components/Value';

export function LedgerDrawer({
  line,
  when,
  mayRead,
  isRetired,
  courtOrdersLeftOut,
  onClose,
}: {
  line: LedgerLine;
  /** An instant on the agency's clock. */
  when: (utc: string) => string;
  /** They may read how the connections stand (interface.read), which says whether anything can be sent again. */
  mayRead: boolean;
  /** The line's connection is retired; undefined while that is not known. */
  isRetired: boolean | undefined;
  courtOrdersLeftOut: boolean;
  onClose: () => void;
}) {
  const user = useCurrentUser();
  const { recordId, connectionId, stateReport } = line;
  const maySendAgain =
    recordId !== null &&
    connectionId !== null &&
    mayRead &&
    !courtOrdersLeftOut &&
    hasPermission(user, Permissions.interfaceReplay);
  return (
    <ModalOverlay isOpen onOpenChange={(open) => !open && onClose()} isDismissable className={styles.overlay}>
      <Modal className={styles.drawer}>
        <Dialog className={styles.drawerDialog}>
          <div className={styles.drawerHead}>
            <Heading slot="title" className={styles.drawerTitle}>
              {line.messageType}
            </Heading>
            {/* The dialog's first control takes the focus as it opens (WAI-ARIA APG). */}
            {/* eslint-disable-next-line jsx-a11y/no-autofocus */}
            <Button autoFocus variant="quiet" aria-label="Close the line" onPress={onClose}>
              <X aria-hidden="true" />
            </Button>
          </div>
          <div className={styles.drawerBody}>
            <section aria-labelledby="line-outcome" className={styles.part}>
              <h3 id="line-outcome">What became of it</h3>
              <LedgerOutcomeMark outcome={line.outcome} />
              <p>{stateReport ? `${stateReport.standing}.` : outcomeText[line.outcome]}</p>
              {line.reasons.length > 0 && (
                <ul className={styles.gaps}>
                  {line.reasons.map((r) => (
                    <li key={r.reason}>{r.label}</li>
                  ))}
                </ul>
              )}
              {line.sentBefore && (
                <p>
                  Something about it was sent there before, so the other system still has that. Somebody may have to
                  tell them.
                </p>
              )}
              {maySendAgain && (
                <SendAgain line={line} connectionId={connectionId} recordId={recordId} isRetired={isRetired} />
              )}
            </section>

            <section aria-labelledby="line-facts" className={styles.part}>
              <h3 id="line-facts">Which {stateReport ? 'report' : 'record'}, and to whom</h3>
              <Facts
                facts={[
                  [stateReport ? 'Report' : 'Record', <LineRecord key="record" line={line} />],
                  ...((stateReport
                    ? [
                        ['Sent on', stateReport.sentOn && formatDate(stateReport.sentOn)],
                        [stateReport.sentOn ? 'Recorded' : 'File first taken out', when(line.atUtc)],
                      ]
                    : [['When', when(line.atUtc)]]) satisfies [string, string | null][]),
                  ['To', line.party],
                  ['Kind of system', stateReport ? null : line.destinationKindLabel],
                  ['Its ORI', line.partyOri],
                  ['Connection', stateReport ? 'None: a person sends it' : line.connectionName],
                  ['Release table', line.releaseTable],
                ]}
              />
            </section>

            {stateReport && <Holds report={stateReport} />}
            {!stateReport && line.outcome !== 'Withheld' && (
              <section aria-labelledby="line-fields" className={styles.part}>
                <h3 id="line-fields">What was sent</h3>
                {line.changes.map((c) => (
                  <p key={c}>{c}.</p>
                ))}
                <p>{line.fields.length > 0 ? `These fields: ${line.fields.join(', ')}.` : 'No field is named.'}</p>
                {recordId !== null && hasPermission(user, Permissions.interfaceContent) && (
                  <Said
                    line={{ id: line.id, recordType: line.recordType, recordId }}
                    until={line.contentKeptUntilUtc}
                    when={when}
                  />
                )}
              </section>
            )}
          </div>
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

/** A count, or nothing for none: a line of zeros says nothing. */
const someOf = (n: number) => (n > 0 ? count(n) : null);

/** How many reports a monthly report to the state holds, for who may open the submission; anyone else is told who knows. */
function Holds({ report }: { report: LineStateReport }) {
  const { reports } = report;
  return (
    <section aria-labelledby="line-holds" className={styles.part}>
      <h3 id="line-holds">What it holds</h3>
      {reports === null && (
        <p className={styles.note}>How many reports it holds is told only to who works on the reports to the state.</p>
      )}
      {reports?.isZeroReport && <p>It says that there was nothing to report for its month.</p>}
      {reports && (
        <Facts
          facts={[
            ['New reports', reports.isZeroReport ? someOf(reports.new) : count(reports.new)],
            ['Changed reports', someOf(reports.changed)],
            ['Reports to delete', someOf(reports.deleted)],
            ['Not answered yet', someOf(reports.noAnswer)],
            ['Rejected', someOf(reports.rejected)],
            ['Kept out of the file', someOf(reports.held)],
          ]}
        />
      )}
    </section>
  );
}

function SendAgain({
  line,
  connectionId,
  recordId,
  isRetired,
}: {
  line: LedgerLine;
  connectionId: string;
  recordId: string;
  isRetired: boolean | undefined;
}) {
  const queryClient = useQueryClient();
  const stands = useQuery(deliveriesQuery(connectionId));
  const [asking, setAsking] = useState(false);
  const [sending, setSending] = useState(false);
  const [ended, setEnded] = useState<'sent' | { error: unknown }>();
  const outcome = useRef<HTMLDivElement>(null);
  if (!stands.data || stands.isPlaceholderData)
    return stands.error ? (
      <ProblemMessage error={stands.error} action="Could not see whether it can be sent again" />
    ) : null;
  // A connection that no rule sends on is not among them, and nor is a retired one.
  const connection = stands.data.connections.find((d) => d.connectionId === connectionId);
  const refusal = whyNotSentAgain(connection, isRetired);

  const send = async () => {
    setAsking(false);
    if (sending) return;
    setSending(true);
    setEnded(undefined);
    try {
      await sendRecordAgain(connectionId, line.recordType, recordId);
      setEnded('sent');
    } catch (error) {
      setEnded({ error });
    } finally {
      setSending(false);
      void deliveriesChanged(queryClient);
      focusAfterDialog(() => outcome.current);
    }
  };
  return (
    <>
      <div ref={outcome} tabIndex={-1} className={styles.notices}>
        {ended === 'sent' && (
          <StatusMessage
            kind="success"
            title={recordAgainTitle(line.recordNumber, stands.data.allHeldUpSinceUtc !== null)}
          >
            <p>{recordAgainText(stands.data.allHeldUpSinceUtc !== null)}</p>
          </StatusMessage>
        )}
        {ended !== undefined && ended !== 'sent' && (
          <ProblemMessage error={ended.error} action="Could not send it again" onDismiss={() => setEnded(undefined)} />
        )}
      </div>
      {refusal ? (
        <p className={styles.note}>It cannot be sent again now. {refusal}</p>
      ) : (
        ended !== 'sent' && (
          <Button isPending={sending} onPress={() => setAsking(true)}>
            <RotateCcw aria-hidden="true" />
            Send again
          </Button>
        )
      )}
      <ConfirmDialog
        isOpen={asking}
        title={`Send ${line.recordNumber} to ${line.connectionName} again?`}
        confirmLabel="Send again"
        cancelLabel="Not now"
        confirmVariant="primary"
        onCancel={() => setAsking(false)}
        onConfirm={() => void send()}
      >
        <p>It goes as it is now, though the other system may have it already. What may not leave is held back.</p>
      </ConfirmDialog>
    </>
  );
}

type SaidOf = Parameters<typeof sentContentQuery>[0];

function Said({ line, until, when }: { line: SaidOf; until: string | null; when: (utc: string) => string }) {
  const [open, setOpen] = useState(false);
  if (until === null) return <p className={styles.note}>What the message said is no longer kept.</p>;
  return (
    <>
      <p className={styles.note}>
        Each time what it said is opened is recorded. It holds a person’s details, so do not copy it anywhere. It is
        deleted after {when(until)}.
      </p>
      <Button onPress={() => setOpen(!open)} aria-expanded={open}>
        {open ? <EyeOff aria-hidden="true" /> : <Eye aria-hidden="true" />}
        {open ? 'Hide' : 'Show'} what it said
      </Button>
      {open && <Content line={line} />}
    </>
  );
}

/** Mounted only while it is open, so what was read is dropped when it is hidden and the next look reads again. */
function Content({ line }: { line: SaidOf }) {
  const { data, error } = useQuery(sentContentQuery(line));
  const shown = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (data) shown.current?.focus();
  }, [data]);
  if (error) return <ProblemMessage error={error} action="Could not open what it said" />;
  if (!data) return <p role="status">Opening what it said…</p>;
  return (
    <div ref={shown} tabIndex={-1} className={styles.content}>
      <Values values={data.fields} />
      {data.lists.map((list) =>
        list.items.map((values, i) => (
          // The items have no name of their own: their place is what tells them apart.
          <div key={`${list.name} ${i}`} className={styles.part}>
            <h4>
              {list.name}, no. {i + 1}
            </h4>
            <Values values={values} />
          </div>
        )),
      )}
    </div>
  );
}

function Values({ values }: { values: SentContent['fields'] }) {
  return (
    <dl className={styles.facts}>
      {values.map((v) => (
        <div key={v.name}>
          <dt>{v.name}</dt>
          <Dd className={styles.value}>
            {v.value === null || v.value === '' ? <span className={styles.note}>Empty</span> : v.value}
          </Dd>
        </div>
      ))}
    </dl>
  );
}
