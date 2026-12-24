// One message, beside the monitor (roadmap 1G.0 PR 9; GET /api/v1/interfaces/messages/{id}): what became of it and why, what
// to do about it, how it came, its tries, and behind a button what it carried. Opening that is recorded, and takes the
// reader's own access to everything in it, which the server decides and says beforehand.
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Eye, EyeOff, RotateCcw, X } from 'lucide-react';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ProblemMessage } from '../../components/ProblemMessage';
import { ModalOverlay } from '../../layout/actionSlot';
import { FixLink, OutcomeMark } from './MessageParts';
import {
  messageContentQuery,
  messageQuery,
  messagesChanged,
  nextStep,
  tryLabel,
  whatHappened,
  type Message,
  type MessageContent,
} from './messages';
import { ReadProblem } from './ReadProblem';
import styles from './messages.module.css';

export function MessageDrawer({
  messageId,
  when,
  onClose,
  onOpen,
  onProcessAgain,
}: {
  messageId: string;
  /** An instant on the agency's clock. */
  when: (utc: string) => string;
  onClose: () => void;
  /** Opens another message in its place (the one this one repeats). */
  onOpen: (messageId: string) => void;
  /** Sends it back; answers when it has gone, and throws what the server refused. */
  onProcessAgain: (message: Message) => Promise<void>;
}) {
  const query = useQuery(messageQuery(messageId));
  const body = useRef<HTMLDivElement>(null);
  const message = query.data;
  return (
    <ModalOverlay isOpen onOpenChange={(open) => !open && onClose()} isDismissable className={styles.overlay}>
      <Modal className={styles.drawer}>
        <Dialog className={styles.drawerDialog}>
          <div className={styles.drawerHead}>
            <Heading slot="title" className={styles.drawerTitle}>
              {message ? `${message.message.messageType} message` : 'Message'}
            </Heading>
            {/* The dialog's first control takes the focus as it opens (WAI-ARIA APG). */}
            {/* eslint-disable-next-line jsx-a11y/no-autofocus */}
            <Button autoFocus variant="quiet" aria-label="Close the message" onPress={onClose}>
              <X aria-hidden="true" />
            </Button>
          </div>
          <div ref={body} tabIndex={-1} className={styles.drawerBody}>
            {message ? (
              <Body
                key={message.message.id}
                message={message}
                when={when}
                onOpen={onOpen}
                onProcessAgain={onProcessAgain}
              />
            ) : isProblem(query.error, ProblemCodes.notFound) ? (
              <p>Your agency has no such message. Test messages are deleted after seven days.</p>
            ) : query.error ? (
              <ReadProblem
                key={messageId}
                query={query}
                action="Could not load the message"
                focusAfter={() => body.current}
              />
            ) : (
              <p role="status">Loading the message…</p>
            )}
          </div>
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

function Body({
  message: m,
  when,
  onOpen,
  onProcessAgain,
}: {
  message: Message;
  when: (utc: string) => string;
  onOpen: (messageId: string) => void;
  onProcessAgain: (message: Message) => Promise<void>;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const { message: item } = m;
  const happened = useRef<HTMLElement>(null);
  const [sending, setSending] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const needsPerson = item.outcome === 'Held' || item.outcome === 'Failed';
  const mayReplay = hasPermission(user, Permissions.interfaceReplay);
  const isKept = m.contentKeptUntilUtc !== null;
  const step = nextStep(item.outcome, item.heldCause, { isOne: true, isKept });

  const again = async () => {
    setSending(true);
    setProblem(undefined);
    try {
      await onProcessAgain(m);
      // The button goes with what it asked for, so the focus goes to what became of the message.
      happened.current?.focus();
    } catch (error) {
      setProblem(error);
      // Someone else may have sent it back, or its connection may have changed: what may be done now is read again.
      void messagesChanged(queryClient);
    } finally {
      setSending(false);
    }
  };

  return (
    <>
      <section ref={happened} tabIndex={-1} aria-labelledby="message-outcome" className={styles.part}>
        <h3 id="message-outcome">What happened</h3>
        <p className={styles.outcomeLine}>
          <OutcomeMark outcome={item.outcome} messageTypeKey={item.messageTypeKey} />
          {item.testMode && <span className={styles.testMark}>Test</span>}
        </p>
        {/* Announced when it changes under the reader: the message was processed again. */}
        <p role="status">{whatHappened(item)}</p>
        {item.reason && <p className={styles.reason}>{item.reason}</p>}
        {item.outcome === 'Waiting' && item.nextAttemptUtc && <p>Next try: {when(item.nextAttemptUtc)}.</p>}
        {step && <p>{step}</p>}
        {problem !== undefined && <ProblemMessage error={problem} action="Could not process it again" />}
        {needsPerson && (
          <div className={styles.actions}>
            {isKept && <FixLink connectionId={item.connectionId} outcome={item.outcome} cause={item.heldCause} />}
            {mayReplay && !m.processAgainRefusal && (
              <Button isPending={sending} onPress={() => void again()}>
                <RotateCcw aria-hidden="true" />
                Process again
              </Button>
            )}
          </div>
        )}
        {needsPerson && mayReplay && m.processAgainRefusal && (
          <p className={styles.note}>
            {isKept ? m.processAgainRefusal : 'It cannot be processed again. What it carried is no longer kept.'}
          </p>
        )}
      </section>

      <section aria-labelledby="message-came" className={styles.part}>
        <h3 id="message-came">How it came</h3>
        <Facts
          facts={[
            ['Connection', item.connectionName],
            ['Received', when(item.receivedUtc)],
            ['From', m.handedInBy],
            // What a system that calls in was answered with, and asks after it by: the two agencies' people name it by this.
            ['Message id', <code key="id">{item.id}</code>],
            ['Place in its file', item.batchPosition === null ? null : item.batchPosition.toLocaleString('en-US')],
            ['Finished', m.processedUtc && when(m.processedUtc)],
            [
              'Processed again',
              m.processAgainUtc && `${when(m.processAgainUtc)}${m.processAgainBy ? `, by ${m.processAgainBy}` : ''}`,
            ],
            [
              'Call',
              item.callId ? (
                <Link className="standaloneLink" to="/calls/$callId" params={{ callId: item.callId }}>
                  {item.callNumber}
                </Link>
              ) : item.recordWithheld ? (
                'One you may not see'
              ) : null,
            ],
            [
              'Repeats',
              m.duplicateOfMessageId && (
                <Button variant="quiet" onPress={() => m.duplicateOfMessageId && onOpen(m.duplicateOfMessageId)}>
                  See the first one
                </Button>
              ),
            ],
            ['Fields filled', m.summary],
          ]}
        />
      </section>

      <section aria-labelledby="message-tries" className={styles.part}>
        <h3 id="message-tries">Tries</h3>
        {m.tries.length === 0 ? (
          <p className={styles.note}>None yet.</p>
        ) : (
          <ol className={styles.tries}>
            {m.tries.map((t) => (
              <li key={t.number} value={t.number}>
                <strong>{tryLabel(t.result, item.messageTypeKey)}</strong>, {when(t.startedUtc)}
                {t.mappingVersion !== null && `, with version ${t.mappingVersion} of the field matching`}
                {t.reason && <span className={styles.tryReason}>{t.reason}</span>}
              </li>
            ))}
          </ol>
        )}
      </section>

      <section aria-labelledby="message-content" className={styles.part}>
        <h3 id="message-content">What it carried</h3>
        <Carried message={m} when={when} />
      </section>
    </>
  );
}

function Facts({ facts }: { facts: [label: string, value: ReactNode][] }) {
  return (
    <dl className={styles.facts}>
      {facts
        .filter(([, value]) => value !== null && value !== undefined && value !== '')
        .map(([label, value]) => (
          <div key={label}>
            <dt>{label}</dt>
            <dd>{value}</dd>
          </div>
        ))}
    </dl>
  );
}

function Carried({ message: m, when }: { message: Message; when: (utc: string) => string }) {
  const [open, setOpen] = useState(false);
  if (m.contentRefusal) return <p className={styles.note}>{m.contentRefusal}</p>;
  return (
    <>
      <p className={styles.note}>
        Each time it is opened is recorded. It can hold a person’s details, so do not copy it anywhere.
        {m.contentKeptUntilUtc && ` It is deleted after ${when(m.contentKeptUntilUtc)}.`}
      </p>
      <Button onPress={() => setOpen(!open)} aria-expanded={open}>
        {open ? <EyeOff aria-hidden="true" /> : <Eye aria-hidden="true" />}
        {open ? 'Hide' : 'Show'} what it carried
      </Button>
      {open && <Content messageId={m.message.id} />}
    </>
  );
}

/** Mounted only while it is open, so what was read is dropped when it is hidden and the next look reads again. */
function Content({ messageId }: { messageId: string }) {
  const { data, error } = useQuery(messageContentQuery(messageId));
  const shown = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (data) shown.current?.focus();
  }, [data]);
  if (error) return <ProblemMessage error={error} action="Could not open what it carried" />;
  if (!data) return <p role="status">Opening what it carried…</p>;
  return (
    <div ref={shown} tabIndex={-1} className={styles.content}>
      {data.itemCount > data.items.length && (
        <p className={styles.note}>
          The first {data.items.length} of {data.itemCount.toLocaleString('en-US')} items.
        </p>
      )}
      {data.items.map((fields, i) => (
        // The items have no name of their own: their place is what tells them apart.
        <ItemFields key={i} fields={fields} title={data.items.length > 1 ? `Item ${i + 1}` : undefined} />
      ))}
    </div>
  );
}

function ItemFields({ fields, title }: { fields: MessageContent['items'][number]; title: string | undefined }) {
  return (
    <>
      {title && <h4>{title}</h4>}
      <dl className={styles.facts}>
        {fields.map((f, i) => (
          <div key={`${i} ${f.name}`}>
            <dt>{f.name}</dt>
            <dd className={styles.value}>
              {f.value === null || f.value === '' ? <span className={styles.note}>Empty</span> : f.value}
              {f.shortened && <span className={styles.note}> (cut short: only its start is shown)</span>}
            </dd>
          </div>
        ))}
      </dl>
    </>
  );
}
