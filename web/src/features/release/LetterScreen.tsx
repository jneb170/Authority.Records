// One letter to a request's requester (Documents/specs/3.4-letters-and-fees.md, /app/release/{id}/letters/{letterId}):
// what the clerk typed, the letter as it prints, and what it still needs. The server composes the letter: this page
// never joins a paragraph itself, and the statements the law fixes are marked as fixed. A draft becomes final once
// (the PDF is drawn and kept, the output number given), and only "Mark sent" moves the request's dates. Nothing here
// says a letter was sent before somebody records that it was.
import { Fragment, useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { zodResolver } from '@hookform/resolvers/zod';
import { useController, useForm, useWatch, type Control } from 'react-hook-form';
import { AlertTriangle, FileCheck2, Send, Trash2 } from 'lucide-react';
import { z } from 'zod';
import { useAgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DownloadPdfButton } from '../../components/DownloadButtons';
import { CheckboxField, SelectField } from '../../components/fields';
import { applyServerErrors, ErrorSummary, fieldId, Form, FormTextField, serverFieldKey } from '../../components/form';
import { FormDialog } from '../../components/FormDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { Dd } from '../../components/Value';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';
import { parseTypedTime } from '../../time/typedTime';
import { formatWallDate } from '../../time/wallClock';
import { formatInstant, toLocalInput, utcInstant } from '../../time/zonedTime';
import {
  discardLetter,
  finalizeLetter,
  letterFile,
  markLetterSent,
  releaseKeys,
  releaseLetterQuery,
  saveLetter,
  type ReleaseLetter,
  type SaveLetterBody,
} from './api';
import { LetterStatusBadge } from './ReleaseBadges';
import { BoolField, ControlledSelect, date as datePattern, DialogForm, useSend } from './RequestDialogs';
import { labelOf, sentMethods, unavailabilities } from './labels';
import styles from './release.module.css';
import fees from './fees.module.css';

type Dialog = 'final' | 'sent' | 'discard';

export function LetterScreen({ requestId, letterId }: { requestId: string; letterId: string }) {
  const settings = useAgencySettings();
  const { data: letter, error } = useQuery(releaseLetterQuery(requestId, letterId));
  useEffect(() => {
    document.title = `${letter ? `Letter ${letter.number}` : 'Letter'} — Authority Records`;
  }, [letter]);
  if (error)
    return (
      <>
        <ProblemMessage error={error} action="Could not load the letter" />
        {error instanceof ApiProblem && error.code === ProblemCodes.notFound && <OtherAgencyHint />}
      </>
    );
  if (settings.error) return <ProblemMessage error={settings.error} action="Could not load the agency's settings" />;
  if (!letter || !settings.data) return <p role="status">Loading…</p>;
  return <LetterView letter={letter} timeZone={settings.data.timeZoneId} clock={settings.data.timeDisplayFormat} />;
}

function LetterView({ letter, timeZone, clock }: { letter: ReleaseLetter; timeZone: string; clock: string }) {
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  const canWrite = hasPermission(user, Permissions.releaseWrite);
  const [dialog, setDialog] = useState<Dialog>();
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [confirming, setConfirming] = useState(false);
  const [dirty, setDirty] = useState(false);
  // The letter the draft's form began with. While something typed is unsaved it stays, whatever is read again behind it
  // (another clerk's save, the window coming back to the front): the form keeps what was typed, and its save is refused
  // as stale by the version it began with. With nothing unsaved the form follows the letter.
  const [begun, setBegun] = useState(letter);
  if (!dirty && begun.version !== letter.version) setBegun(letter);
  const [today] = useState(() => toLocalInput(Date.now(), timeZone).slice(0, 10));
  const draft = letter.status === 'Draft';
  const final = letter.status === 'Final';
  const sent = letter.status === 'Sent';
  // A closed request takes no new letter, no change to a draft and no step, so a final letter on it is marked sent
  // only after the request is reopened (as the step by hand is); a draft or an unsent final can still be thrown away.
  const canEdit = canWrite && draft && !letter.requestClosed;

  /** A change answers the letter read back; the request (its steps, its dates, its list of letters) is read again. */
  const changed = async (next: unknown) => {
    const key = releaseKeys.letter(letter.requestId, letter.id);
    if (next && typeof next === 'object' && 'preview' in next) queryClient.setQueryData(key, next as ReleaseLetter);
    else await queryClient.invalidateQueries({ queryKey: key });
    await queryClient.invalidateQueries({ queryKey: releaseKeys.request(letter.requestId) });
    await queryClient.invalidateQueries({ queryKey: ['release', 'list'] });
  };
  /** A refusal as stale (409): the letter is read again, to be seen as it is now before the next try. */
  const reread = async (e: unknown) => {
    if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency)
      await queryClient.invalidateQueries({ queryKey: releaseKeys.letter(letter.requestId, letter.id) });
  };
  const sending =
    <T,>(send: (body: T) => Promise<unknown>, done: string) =>
    async (body: T) => {
      try {
        await changed(await send(body));
        setNotice(done);
      } catch (e) {
        await reread(e);
        throw e;
      }
    };

  /** Making an unconfirmed letter final again confirms the one that is stored: nothing is drawn or numbered twice (#330). */
  const confirm = async () => {
    setProblem(undefined);
    setNotice(undefined);
    setConfirming(true);
    try {
      await sending(
        (body: { textChecked: boolean; expectedVersion: string; textFingerprint: string }) =>
          finalizeLetter(letter.requestId, letter.id, body),
        'The letter is confirmed. It is not marked sent.',
      )({ textChecked: true, expectedVersion: letter.version, textFingerprint: letter.textFingerprint });
    } catch (e) {
      setProblem(e);
    } finally {
      setConfirming(false);
    }
  };

  return (
    <>
      <PageHeader
        eyebrow={
          <>
            Letter to the requester of{' '}
            <Link to="/release/$requestId" params={{ requestId: letter.requestId }}>
              {letter.requestNumber}
            </Link>
          </>
        }
        title={letter.kindLabel}
        meta={
          <span className={styles.badges}>
            <LetterStatusBadge status={letter.status} />
            <span className={styles.mono}>{letter.number}</span>
            {letter.citation && <span>{letter.citation}</span>}
          </span>
        }
        actions={
          <>
            {letter.fileReady && (
              <DownloadPdfButton
                label="Download the letter (PDF)"
                busyLabel="Getting the letter…"
                failure="Could not get the letter"
                send={letterFile(letter.requestId, letter.id)}
                fallbackName={`${letter.number}.pdf`}
              />
            )}
            {canWrite && (draft || final) && (
              <Button onPress={() => setDialog('discard')}>
                <Trash2 aria-hidden="true" />
                Throw away
              </Button>
            )}
            {canEdit && (
              <Button
                variant="primary"
                isDisabled={dirty || letter.missing.length > 0}
                onPress={() => setDialog('final')}
              >
                <FileCheck2 aria-hidden="true" />
                Make final
              </Button>
            )}
            {canWrite && final && letter.unconfirmed && (
              <Button variant="primary" isPending={confirming} onPress={() => void confirm()}>
                <FileCheck2 aria-hidden="true" />
                Confirm the letter
              </Button>
            )}
            {canWrite && final && !letter.unconfirmed && !letter.requestClosed && !letter.cannotSend && (
              <Button variant="primary" onPress={() => setDialog('sent')}>
                <Send aria-hidden="true" />
                Mark sent
              </Button>
            )}
          </>
        }
      />
      <div className={styles.stack}>
        {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
        {problem !== undefined && <ProblemMessage error={problem} action="Could not confirm the letter" />}
        {final && letter.unconfirmed && (
          <StatusMessage kind="warning" title="This letter is not confirmed yet">
            It was drawn and numbered, but the entry in the audit trail that goes with it was not written. Confirm the
            letter before it is opened or sent: the stored PDF and its output number stay as they are.
          </StatusMessage>
        )}
        {final && !letter.unconfirmed && (
          <p className={styles.refusal}>
            <AlertTriangle aria-hidden="true" /> This letter is final and nobody has recorded that it was sent. The
            request&apos;s steps and dates have not changed.
            {!letter.cannotSend && ' Mark it sent once it has left the agency.'}
          </p>
        )}
        {final && letter.cannotSend && (
          <StatusMessage kind="warning" title="This letter cannot be marked sent now">
            {letter.cannotSend}
          </StatusMessage>
        )}
        {final && letter.promisePassed && (
          <StatusMessage kind="warning" title="The day and hour this letter gives have passed">
            Do not send it now: it would tell the requester that the information will be available at a time already
            gone. Throw it away and write a new letter. If it went out before then, mark it sent with the day it went.
          </StatusMessage>
        )}
        {final && letter.requestClosed && (
          <StatusMessage kind="info" title="The request is closed">
            A closed request takes no step. Reopen the request to mark this letter sent, or throw the letter away if it
            did not go out.
          </StatusMessage>
        )}
        {draft && letter.requestClosed && (
          <StatusMessage kind="info" title="The request is closed">
            A draft on a closed request cannot be changed or made final. Reopen the request, or throw the draft away.
          </StatusMessage>
        )}
        {draft && !letter.wordingReviewed && (
          <StatusMessage kind="warning" title="Your attorney has not reviewed this wording">
            The opening and closing of this letter are the wording supplied with the product or typed by your agency,
            and nobody has recorded an attorney&apos;s review of it.
            {letter.citation &&
              ' The statements marked as required follow the statute as it read on the day they were written; they are not the Attorney General\u2019s forms.'}
          </StatusMessage>
        )}
        {(draft || final) && letter.delivery && (
          <StatusMessage kind="info" title="How this letter has to go out">
            {letter.delivery}
          </StatusMessage>
        )}
        {draft && letter.missing.length > 0 && (
          <section className={styles.card} aria-labelledby="letter-missing">
            <h2 id="letter-missing" className={styles.cardTitle}>
              Before this letter can be made final
            </h2>
            <ul className={styles.list}>
              {letter.missing.map((m) => (
                <li key={m.code}>{m.message}</li>
              ))}
            </ul>
          </section>
        )}
        {draft && letter.nameWarnings.length > 0 && (
          <section className={styles.refusal} aria-labelledby="letter-names">
            <h2 id="letter-names">Check what you typed</h2>
            <ul className={styles.list}>
              {letter.nameWarnings.map((w) => (
                <li key={w}>{w}</li>
              ))}
            </ul>
          </section>
        )}
        {(sent || final || letter.status === 'Discarded') && (
          <LetterFacts letter={letter} timeZone={timeZone} clock={clock} />
        )}
        {canEdit && (
          <DraftForm
            // A saved letter starts the form afresh; one read again behind something typed does not (begun, above).
            key={begun.version}
            letter={begun}
            clock={clock}
            onDirty={setDirty}
            onSaved={async (next) => {
              await changed(next);
              setDirty(false);
              setNotice('The draft is saved.');
            }}
            onConflict={reread}
            onLoadSaved={() => setDirty(false)}
          />
        )}
        <Preview letter={letter} />
        {draft && (
          <p className={styles.note}>
            The check of what you typed looks only for victims who have a pseudonym on the reports this request names,
            and only those you may see: their names, addresses, phone numbers, dates of birth and vehicles. It does not
            read for anything else that must be withheld, such as a child&apos;s name: read the letter before you make
            it final.
          </p>
        )}
      </div>
      {dialog === 'final' && (
        <FinalDialog
          letter={letter}
          onSend={sending(
            (body) => finalizeLetter(letter.requestId, letter.id, body),
            'The letter is final. It is not marked sent.',
          )}
          onClose={() => setDialog(undefined)}
        />
      )}
      {dialog === 'sent' && (
        <SentDialog
          letter={letter}
          today={today}
          onSend={sending(
            (body) => markLetterSent(letter.requestId, letter.id, body),
            'The letter is marked sent, and the step is recorded on the request.',
          )}
          onClose={() => setDialog(undefined)}
        />
      )}
      {dialog === 'discard' && (
        <DiscardDialog
          letter={letter}
          onSend={sending(
            (body) => discardLetter(letter.requestId, letter.id, body),
            'The letter is thrown away. Nothing was recorded on the request.',
          )}
          onClose={() => setDialog(undefined)}
        />
      )}
    </>
  );
}

// ----- What is recorded of a letter no longer a draft ---------------------------------------------------------------

function LetterFacts({ letter, timeZone, clock }: { letter: ReleaseLetter; timeZone: string; clock: string }) {
  return (
    <section className={styles.card} aria-labelledby="letter-facts">
      <h2 id="letter-facts" className={styles.cardTitle}>
        What is recorded
      </h2>
      <dl className={styles.facts}>
        {letter.finalAtUtc && (
          <div className={styles.fact}>
            <dt>Made final</dt>
            <Dd>
              {formatInstant(utcInstant(letter.finalAtUtc), timeZone, clock)}
              <span className={styles.citation}>{letter.finalByName ?? 'A user with no name set'}</span>
            </Dd>
          </div>
        )}
        {letter.outputNumber && (
          <div className={styles.fact}>
            <dt>Output number</dt>
            <Dd className={styles.mono}>{letter.outputNumber}</Dd>
          </div>
        )}
        {letter.finalAtUtc && (
          <div className={styles.fact}>
            <dt>Sent</dt>
            {letter.sentOn ? (
              <Dd>
                {formatWallDate(letter.sentOn)}
                <span className={styles.citation}>
                  {[
                    letter.sentMethod && labelOf(sentMethods, letter.sentMethod),
                    letter.certifiedMailNumber && `no. ${letter.certifiedMailNumber}`,
                    letter.sentByName ?? 'A user with no name set',
                  ]
                    .filter(Boolean)
                    .join(', ')}
                </span>
              </Dd>
            ) : (
              <Dd standIn>Not recorded as sent</Dd>
            )}
          </div>
        )}
        {letter.discardedAtUtc && (
          <div className={styles.fact}>
            <dt>Thrown away</dt>
            <Dd>
              {formatInstant(utcInstant(letter.discardedAtUtc), timeZone, clock)}
              {letter.discardReason && <span className={styles.citation}>{letter.discardReason}</span>}
            </Dd>
          </div>
        )}
        {letter.sha256 && (
          <div className={`${styles.fact} ${styles.wide}`}>
            <dt>SHA-256 of the stored PDF</dt>
            <Dd className={styles.mono}>{letter.sha256}</Dd>
          </div>
        )}
      </dl>
      {letter.finalAtUtc && !letter.fileReady && !letter.unconfirmed && letter.status !== 'Discarded' && (
        <p className={styles.note}>The stored PDF of this letter is no longer available.</p>
      )}
    </section>
  );
}

// ----- The letter as it prints ---------------------------------------------------------------------------------------

const sourceNote: Record<string, string> = {
  Required: 'Required statement',
  Typed: 'Typed for this letter',
};

function Preview({ letter }: { letter: ReleaseLetter }) {
  const p = letter.preview;
  return (
    <section className={styles.card} aria-labelledby="letter-preview">
      <h2 id="letter-preview" className={styles.cardTitle}>
        {letter.status === 'Draft' ? 'The letter as it will print' : 'The letter'}
      </h2>
      <div className={styles.letterPage}>
        <p className={styles.letterHead}>
          <strong>{p.agencyHeading}</strong>
          {p.agencyAddressLine && <span>{p.agencyAddressLine}</span>}
        </p>
        <p>{p.date}</p>
        <p className={styles.letterLines}>
          <span>{p.recipientName}</span>
          {p.addressLines.map((line, i) => (
            <span key={`${i}-${line}`}>{line}</span>
          ))}
        </p>
        <p className={styles.letterLines}>
          {p.referenceLines.map((line, i) => (
            <span key={`${i}-${line}`}>{i === 0 ? `Re: ${line}` : line}</span>
          ))}
        </p>
        <p>Dear {p.recipientName}:</p>
        {p.paragraphs.map((para, i) => (
          <Fragment key={`${i}-${para.source}`}>
            <div className={para.source === 'Required' ? styles.letterFixed : undefined}>
              {sourceNote[para.source] && <span className={styles.letterSource}>{sourceNote[para.source]}</span>}
              <p className={styles.letterText}>{para.text}</p>
            </div>
            {/* A statement's lines print after its opening (ReleaseLetterDocument.Lines). */}
            {i === 0 && p.fees && <LetterFees table={p.fees} />}
          </Fragment>
        ))}
        <p className={styles.letterLines}>
          <span>Sincerely,</span>
          <span>{p.signerName ?? '(no signer chosen)'}</span>
          {p.signerTitle && <span>{p.signerTitle}</span>}
          <span>{p.agencyHeading}</span>
        </p>
        {p.enclosures.length > 0 && (
          <p className={styles.letterLines}>
            {p.enclosures.map((line, i) => (
              <span key={`${i}-${line}`}>{line}</span>
            ))}
          </p>
        )}
        <p className={styles.letterFoot}>{p.footer}</p>
      </div>
      <p className={styles.note}>
        {letter.status === 'Draft'
          ? 'Save the draft to see a change here. A required statement cannot be edited or removed: the agency can change only the opening and closing, on the letter wording page.'
          : letter.finalAtUtc
            ? 'This is the letter read from what was kept when it was made final. The stored PDF is the record of what was drawn.'
            : 'This draft was thrown away. It was never made final, so there is no PDF of it.'}
      </p>
    </section>
  );
}

/** The itemized charges as a statement letter prints them. */
function LetterFees({ table }: { table: NonNullable<ReleaseLetter['preview']['fees']> }) {
  return (
    <table className={fees.table}>
      <caption className={fees.caption}>{table.title}</caption>
      <thead>
        <tr>
          <th scope="col">What</th>
          <th scope="col" className={fees.number}>
            How many
          </th>
          <th scope="col" className={`${fees.number} ${fees.rate}`}>
            Rate
          </th>
          <th scope="col" className={fees.number}>
            Amount
          </th>
        </tr>
      </thead>
      <tbody>
        {table.rows.map((row, i) => (
          <tr key={i}>
            <td>
              {row.what}
              {row.note && <span className={fees.rule}>{row.note}</span>}
            </td>
            <td className={fees.number}>{row.quantity}</td>
            <td className={`${fees.number} ${fees.rate}`}>{row.rate}</td>
            <td className={`${fees.number} ${fees.amount}`}>{row.amount}</td>
          </tr>
        ))}
      </tbody>
      <tfoot>
        <tr>
          <th scope="row">Estimated total</th>
          <td className={fees.number} />
          <td className={`${fees.number} ${fees.rate}`} />
          <td className={`${fees.number} ${fees.amount}`}>{table.total}</td>
        </tr>
      </tfoot>
    </table>
  );
}

// ----- The draft ------------------------------------------------------------------------------------------------------

const draftId = 'letter-draft';

const draftSchema = z.object({
  // ReleaseLetters' limits.
  recipientName: z.string().trim().min(1, 'Give the name the letter is addressed to.').max(200),
  address: z.string().max(500),
  saveAddressToRequest: z.boolean(),
  about: z.string().max(300),
  body: z.string().max(4000),
  availableOn: z.string().refine((v) => v === '' || datePattern.test(v), 'Give a date.'),
  availableAt: z
    .string()
    .refine((v) => v.trim() === '' || parseTypedTime(v) !== undefined, 'Give an hour, such as 1430 or 2:30p.'),
  unavailability: z.string(),
  determination: z.string().max(300),
  enclosureConfirmed: z.boolean(),
  signerUserId: z.string(),
});
type DraftValues = z.infer<typeof draftSchema>;

const draftLabels: Record<keyof DraftValues, string> = {
  recipientName: 'Addressed to',
  address: 'Address',
  saveAddressToRequest: 'Save the address on the request',
  about: 'About',
  body: 'Text',
  availableOn: 'Available on',
  availableAt: 'At',
  unavailability: 'Why it is unavailable now',
  determination: 'Previous determination',
  enclosureConfirmed: 'Enclosure',
  signerUserId: 'Signed by',
};

function draftField(serverName: string): keyof DraftValues | undefined {
  const key = serverFieldKey(serverName);
  return (Object.keys(draftLabels) as (keyof DraftValues)[]).find((k) => k.toLowerCase() === key);
}

/** "14:30:00" as the form takes it back: "14:30", which either clock's typing accepts. The preview words it as it prints. */
const shownHour = (value: string | null) => (value ? value.slice(0, 5) : '');

function DraftForm({
  letter,
  clock,
  onDirty,
  onSaved,
  onConflict,
  onLoadSaved,
}: {
  /** The letter the form began with; its version is the one the save names. */
  letter: ReleaseLetter;
  clock: string;
  onDirty: (dirty: boolean) => void;
  onSaved: (next: unknown) => Promise<void>;
  onConflict: (e: unknown) => Promise<void>;
  /** Gives up what was typed for the draft as it was saved last. */
  onLoadSaved: () => void;
}) {
  const form = useForm<DraftValues>({
    resolver: zodResolver(draftSchema),
    defaultValues: {
      recipientName: letter.recipientName,
      address: letter.address ?? '',
      saveAddressToRequest: false,
      about: letter.about ?? '',
      body: letter.body ?? '',
      availableOn: letter.availableOn ?? '',
      availableAt: shownHour(letter.availableAt),
      unavailability: letter.unavailability ?? '',
      determination: letter.determination ?? '',
      enclosureConfirmed: letter.enclosureConfirmed,
      signerUserId: letter.signerUserId ?? '',
    },
    shouldFocusError: false,
  });
  const isDirty = form.formState.isDirty;
  useReportUnsaved(isDirty);
  useEffect(() => {
    onDirty(isDirty);
    return () => onDirty(false);
  }, [isDirty, onDirty]);
  const [problem, setProblem] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const save = useMutation({
    mutationFn: (body: SaveLetterBody) => saveLetter(letter.requestId, letter.id, body),
  });
  const submit = form.handleSubmit(async (v) => {
    setProblem(undefined);
    setUnplaced([]);
    const hour = parseTypedTime(v.availableAt);
    try {
      const next = await save.mutateAsync({
        recipientName: v.recipientName.trim(),
        address: v.address.trim() || null,
        about: v.about.trim() || null,
        body: v.body.trim() || null,
        availableOn: v.availableOn || null,
        availableAt: hour ? `${hour}:00` : null,
        unavailability: v.unavailability || null,
        determination: v.determination.trim() || null,
        enclosureConfirmed: v.enclosureConfirmed,
        signerUserId: v.signerUserId || null,
        saveAddressToRequest: v.saveAddressToRequest,
        expectedVersion: letter.version,
      });
      await onSaved(next);
    } catch (e) {
      const { handled, unplaced: rest } = applyServerErrors(e, form, draftField);
      if (handled) setUnplaced(rest);
      else setProblem(e);
      await onConflict(e);
    }
  });
  const kind = letter.kind;
  const dated = kind === 'MoreTime' || kind === 'InUseOrStorage';
  const asks = kind === 'Clarification';
  return (
    <section className={styles.card} aria-labelledby="letter-draft-title">
      <h2 id="letter-draft-title" className={styles.cardTitle}>
        The draft
      </h2>
      <Form id={draftId} label="The letter's draft" onSubmit={(e) => void submit(e)}>
        <div className={styles.stack}>
          <ErrorSummary
            formId={draftId}
            errors={form.formState.errors}
            labels={draftLabels}
            other={unplaced}
            submitCount={form.formState.submitCount}
          />
          {problem !== undefined && <ProblemMessage error={problem} action="Could not save the draft" />}
          {problem instanceof ApiProblem && problem.code === ProblemCodes.concurrency && (
            <div className={styles.formActions}>
              <Button onPress={onLoadSaved}>Load the saved draft</Button>
              <span className={styles.note}>
                What you typed is still in the form. The letter shown below is the draft as it was saved last. Loading
                it into the form drops what you typed: copy what you need first.
              </span>
            </div>
          )}
          <div className={styles.grid}>
            <FormTextField
              formId={draftId}
              name="recipientName"
              control={form.control}
              label={draftLabels.recipientName}
              isRequired
              maxLength={200}
            />
            <SignerField control={form.control} letter={letter} />
            <FormTextField
              formId={draftId}
              name="address"
              control={form.control}
              label={draftLabels.address}
              className={styles.wide}
              multiline
              rows={3}
              maxLength={500}
              help="The mailing address, each line as it should print, or the e-mail address the letter goes to."
            />
            <div className={styles.wide}>
              <BoolField
                control={form.control}
                name="saveAddressToRequest"
                label="Also save this address as the requester's contact on the request"
              />
            </div>
            <FormTextField
              formId={draftId}
              name="about"
              control={form.control}
              label={draftLabels.about}
              className={styles.wide}
              maxLength={300}
              help="A second line under the request's number and date, in your words. Do not name a person here whose name must be withheld."
            />
            {/* Only the Texas letter says which of the two it is. */}
            {kind === 'InUseOrStorage' && letter.citation && (
              <ControlledSelect
                formId={draftId}
                name="unavailability"
                control={form.control}
                label={draftLabels.unavailability}
                options={unavailabilities}
              />
            )}
            {dated && (
              <>
                <FormTextField
                  formId={draftId}
                  name="availableOn"
                  control={form.control}
                  label={draftLabels.availableOn}
                  type="date"
                />
                <FormTextField
                  formId={draftId}
                  name="availableAt"
                  control={form.control}
                  label={draftLabels.availableAt}
                  placeholder={clock === '12h' ? '2:30p' : '1430'}
                  inputMode="text"
                  maxLength={10}
                />
              </>
            )}
            {kind === 'PreviousDetermination' && (
              <FormTextField
                formId={draftId}
                name="determination"
                control={form.control}
                label={draftLabels.determination}
                className={styles.wide}
                maxLength={300}
                placeholder="OR2026-01234"
                help="The ruling or decision your agency relies on, as it should print. The product does not check that it covers this information. If only part of the information is withheld, say which part in the paragraph below. Do not use this letter for information withheld without a ruling under section 552.024, 552.1175, 552.130, 552.136 or 552.138: the Attorney General publishes a form letter for each of those."
              />
            )}
            {kind === 'RulingNotice' && (
              <div className={styles.wide}>
                <BoolField
                  control={form.control}
                  name="enclosureConfirmed"
                  label="A copy of the agency's letter to the Attorney General goes with this letter, redacted if it discloses the information"
                />
              </div>
            )}
            <FormTextField
              formId={draftId}
              name="body"
              control={form.control}
              label={asks ? 'What the agency asks the requester' : 'A paragraph of your own (optional)'}
              className={styles.wide}
              multiline
              rows={asks ? 6 : 4}
              maxLength={4000}
              isRequired={asks}
              help={
                asks && letter.citation
                  ? 'It prints as typed. Ask what is unclear, or how a large request might be narrowed; do not ask what the information will be used for (section 552.222(b)). Do not write a name, address or detail that must be withheld.'
                  : 'It prints as typed, after the required statements and before the closing. Do not write a name, address or detail that must be withheld.'
              }
            />
          </div>
          <div className={styles.formActions}>
            <Button type="submit" variant="primary" isPending={form.formState.isSubmitting}>
              Save the draft
            </Button>
            {isDirty && <span className={styles.note}>Save the draft before making the letter final.</span>}
          </div>
        </div>
      </Form>
    </section>
  );
}

function SignerField({ control, letter }: { control: Control<DraftValues>; letter: ReleaseLetter }) {
  const { field, fieldState } = useController({ name: 'signerUserId', control });
  return (
    <SelectField
      id={fieldId(draftId, 'signerUserId')}
      label={draftLabels.signerUserId}
      options={[{ id: '', label: 'Not chosen' }, ...letter.signers.map((s) => ({ id: s.userId, label: s.name }))]}
      selectedKey={field.value}
      onSelectionChange={field.onChange}
      error={fieldState.error?.message}
      help={`${letter.preview.signerTitle ? `Printed above the title \u201c${letter.preview.signerTitle}\u201d.` : 'The agency has no title set for it.'} A user of the agency who is active and has a name set.`}
    />
  );
}

// ----- Final, sent, thrown away -----------------------------------------------------------------------------------------

const finalSchema = z.object({
  textChecked: z.boolean().refine((v) => v, 'Confirm that you have read the letter.'),
});

function FinalDialog({
  letter,
  onSend,
  onClose,
}: {
  letter: ReleaseLetter;
  onSend: (body: { textChecked: boolean; expectedVersion: string; textFingerprint: string }) => Promise<void>;
  onClose: () => void;
}) {
  const formId = 'letter-final';
  // What the clerk read when they pressed "Make final": the letter's version, and the letter as it prints.
  const [read] = useState({ expectedVersion: letter.version, textFingerprint: letter.textFingerprint });
  const form = useForm<z.infer<typeof finalSchema>>({
    resolver: zodResolver(finalSchema),
    defaultValues: { textChecked: false },
    shouldFocusError: false,
  });
  const { problem, unplaced, send } = useSend(form, (name) =>
    serverFieldKey(name) === 'textchecked' ? 'textChecked' : undefined,
  );
  const submit = form.handleSubmit((v) => send(() => onSend({ ...v, ...read }), onClose));
  const { field, fieldState } = useController({ name: 'textChecked', control: form.control });
  return (
    <FormDialog isOpen title="Make the letter final" onCancel={onClose}>
      <DialogForm
        formId={formId}
        label="Make the letter final"
        onSubmit={() => void submit()}
        problem={problem}
        errors={form.formState.errors}
        unplaced={unplaced}
        submitCount={form.formState.submitCount}
        labels={{ textChecked: 'Read and checked' }}
        submitLabel="Make final"
        isPending={form.formState.isSubmitting}
        onCancel={onClose}
      >
        <p>
          The letter is drawn as a PDF and kept as it is, with an output number. It cannot be changed afterwards: a
          mistake found later means throwing this letter away and writing another. Making it final records nothing on
          the request.
        </p>
        {letter.nameWarnings.length > 0 && (
          <p className={styles.refusal}>
            The check found a protected victim&apos;s name or detail in what you typed. Go back and change it unless you
            are certain the letter may say it.
          </p>
        )}
        {letter.delivery && <p>{letter.delivery}</p>}
        <CheckboxField
          id={fieldId(formId, 'textChecked')}
          label="I have read the letter as it prints, and what I typed holds nothing that must be withheld from this requester"
          isSelected={field.value}
          onChange={field.onChange}
          error={fieldState.error?.message}
        />
      </DialogForm>
    </FormDialog>
  );
}

function SentDialog({
  letter,
  today,
  onSend,
  onClose,
}: {
  letter: ReleaseLetter;
  today: string;
  onSend: (body: {
    sentOn: string;
    method: string;
    certifiedMailNumber?: string;
    expectedVersion: string;
  }) => Promise<void>;
  onClose: () => void;
}) {
  const formId = 'letter-sent';
  const [version] = useState(letter.version);
  const [schema] = useState(() =>
    z.object({
      sentOn: z
        .string()
        .regex(datePattern, 'Give the date it was sent.')
        .refine((v) => v <= today, 'A letter is marked sent on or after the day it went, not before.')
        .refine(
          (v) => v >= letter.earliestSentOn,
          `The letter was not sent before ${formatWallDate(letter.earliestSentOn)}.`,
        ),
      method: z.string().min(1, 'Choose how it was sent.'),
      // ReleaseLetters.CertifiedNumberMaxLength.
      certifiedMailNumber: z.string().max(40),
    }),
  );
  const form = useForm<z.infer<typeof schema>>({
    resolver: zodResolver(schema),
    defaultValues: { sentOn: today, method: '', certifiedMailNumber: '' },
    shouldFocusError: false,
  });
  const { problem, unplaced, send } = useSend(form, (name) => {
    const key = serverFieldKey(name);
    return key === 'senton'
      ? 'sentOn'
      : key === 'method'
        ? 'method'
        : key === 'certifiedmailnumber'
          ? 'certifiedMailNumber'
          : undefined;
  });
  const method = useWatch({ control: form.control, name: 'method' });
  const submit = form.handleSubmit((v) =>
    send(
      () =>
        onSend({
          sentOn: v.sentOn,
          method: v.method,
          ...(v.method === 'CertifiedMail' && v.certifiedMailNumber.trim()
            ? { certifiedMailNumber: v.certifiedMailNumber.trim() }
            : {}),
          expectedVersion: version,
        }),
      onClose,
    ),
  );
  return (
    <FormDialog isOpen title="Mark the letter sent" onCancel={onClose}>
      <DialogForm
        formId={formId}
        label="Mark the letter sent"
        onSubmit={() => void submit()}
        problem={problem}
        errors={form.formState.errors}
        unplaced={unplaced}
        submitCount={form.formState.submitCount}
        labels={{ sentOn: 'Sent on', method: 'Sent by', certifiedMailNumber: 'Certified mail number' }}
        submitLabel="Mark sent"
        isPending={form.formState.isSubmitting}
        onCancel={onClose}
      >
        <p>
          This records the step on the request with the date you give, as recording it by hand does, and the
          request&apos;s dates follow from it. It cannot be taken back here.
        </p>
        <FormTextField formId={formId} name="sentOn" control={form.control} label="Sent on" type="date" isRequired />
        <ControlledSelect
          formId={formId}
          name="method"
          control={form.control}
          label="Sent by"
          options={sentMethods}
          description={letter.delivery ?? undefined}
        />
        {method === 'CertifiedMail' && (
          <FormTextField
            formId={formId}
            name="certifiedMailNumber"
            control={form.control}
            label="Certified mail number"
            maxLength={40}
          />
        )}
      </DialogForm>
    </FormDialog>
  );
}

const discardSchema = z.object({
  // ReleaseLetters.ReasonMaxLength.
  reason: z.string().trim().min(1, 'Give the reason.').max(500),
});

function DiscardDialog({
  letter,
  onSend,
  onClose,
}: {
  letter: ReleaseLetter;
  onSend: (body: { reason: string; expectedVersion: string }) => Promise<void>;
  onClose: () => void;
}) {
  const formId = 'letter-discard';
  const [version] = useState(letter.version);
  const form = useForm<z.infer<typeof discardSchema>>({
    resolver: zodResolver(discardSchema),
    defaultValues: { reason: '' },
    shouldFocusError: false,
  });
  const { problem, unplaced, send } = useSend(form, (name) =>
    serverFieldKey(name) === 'reason' ? 'reason' : undefined,
  );
  const submit = form.handleSubmit((v) =>
    send(() => onSend({ reason: v.reason.trim(), expectedVersion: version }), onClose),
  );
  return (
    <FormDialog isOpen title="Throw the letter away" onCancel={onClose}>
      <DialogForm
        formId={formId}
        label="Throw the letter away"
        onSubmit={() => void submit()}
        problem={problem}
        errors={form.formState.errors}
        unplaced={unplaced}
        submitCount={form.formState.submitCount}
        labels={{ reason: 'Reason' }}
        submitLabel="Throw away"
        isPending={form.formState.isSubmitting}
        onCancel={onClose}
      >
        <p>
          {letter.status === 'Final'
            ? 'The letter stays on the request as thrown away, with its PDF and output number, and can no longer be marked sent. Do this only for a letter that did not go out.'
            : 'The draft stays on the request as thrown away. Nothing was recorded on the request for it.'}
        </p>
        <FormTextField
          formId={formId}
          name="reason"
          control={form.control}
          label="Reason"
          isRequired
          multiline
          rows={3}
          maxLength={500}
        />
      </DialogForm>
    </FormDialog>
  );
}
