// The probable cause affidavit of an arrest (post-MVP item 12, PR 2; Documents/specs/narrative-kinds.md, "The affidavit"):
// written here, printed, signed on paper, marked as sworn and kept. It saves by itself, without the arrest's lock and
// whatever the arrest's review says, because the magistrate's clock does not wait for either. The statement is a narrative,
// edited under its own lock (NarrativeEditor); what is missing, who may write and what the state calls the document come
// with the read, so no state's rule is here. An arrest without one gets one line with its button, and a reader who could
// not write one gets nothing.
import { useRef, useState, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { FilePlus2, Pencil, Stamp, Trash2 } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { deleteNarrative } from '../../api/narratives';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ChoiceField } from '../../components/ChoiceField';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DownloadPdfButton } from '../../components/DownloadButtons';
import { FormDialog } from '../../components/FormDialog';
import { writtenLine } from '../../components/NarrativeKind';
import { NarrativeEditor, type NarrativeEditorOwner } from '../../components/NarrativesSection';
import { ProblemMessage } from '../../components/ProblemMessage';
import { PseudonymCorrection, textWithheldHint } from '../../components/PseudonymNote';
import { StatusBadge } from '../../components/StatusBadge';
import { StatusMessage } from '../../components/StatusMessage';
import { Dd, StandIn } from '../../components/Value';
import { CheckboxField } from '../../components/fields';
import { focusAfterDialog, focusWhenPresent } from '../../components/focusAfterDialog';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { AffidavitSigningForm } from './AffidavitSigningForm';
import {
  affidavitPrintFile,
  arrestAffidavitsQuery,
  arrestKeys,
  printAffidavit,
  saveAffidavitChoices,
  startAffidavit,
  unlessDeleted,
  type ArrestAffidavit,
  type ArrestAffidavits,
} from './api';
import { formatWallClock } from './wallClock';
import styles from './affidavit.module.css';
import cards from './arrests.module.css';

const headingId = 'arrest-sec-affidavit';
/** AffidavitForms: with an oath before somebody else, or with the affiant's own declaration, which is signed unsworn. */
const Declaration = 'Declaration';

export interface AffidavitSectionProps {
  arrestId: string;
  user: CurrentUser;
  settings: AgencySettings;
  /** Who the arrest names as arresting officer, the affiant unless the writer is. */
  arrestingOfficerId?: string | null | undefined;
  /** The arrest has changes not saved yet: a print reads the saved arrest, and the section says so. */
  hasUnsavedChanges?: boolean;
}

export function AffidavitSection({
  arrestId,
  user,
  settings,
  arrestingOfficerId,
  hasUnsavedChanges = false,
}: AffidavitSectionProps) {
  const queryClient = useQueryClient();
  const { data, error } = useQuery({
    ...arrestAffidavitsQuery(arrestId),
    enabled: unlessDeleted(queryClient, arrestId),
  });
  // The one whose statement is being written, as it was when its editor opened: the editor keeps the text on screen even
  // if a refresh no longer has the affidavit.
  const [editing, setEditing] = useState<ArrestAffidavit>();
  const [starting, setStarting] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [said, setSaid] = useState<string>();
  const heading = useRef<HTMLHeadingElement>(null);

  /** Shows what a change answered with, and reads again what else says whether an affidavit is sworn. */
  const show = async (now: ArrestAffidavits | undefined) => {
    if (now) queryClient.setQueryData(arrestKeys.affidavits(arrestId), now);
    else await queryClient.invalidateQueries({ queryKey: arrestKeys.affidavits(arrestId) });
    void queryClient.invalidateQueries({ queryKey: arrestKeys.custody(arrestId) });
    void queryClient.invalidateQueries({ queryKey: ['cases', 'detail'] });
  };
  const start = async (replaces?: ArrestAffidavit) => {
    if (starting) return;
    setStarting(true);
    setProblem(undefined);
    setSaid(undefined);
    try {
      const now = await startAffidavit(arrestId, replaces?.id);
      await show(now);
      // Straight to writing: nothing else is asked of the officer first.
      const started = now?.affidavits.reduce((a, b) => (b.number > a.number ? b : a));
      if (started) setEditing(started);
    } catch (e) {
      setProblem(e);
    } finally {
      setStarting(false);
    }
  };

  if (error && !data)
    return (
      <section className={cards.card} aria-labelledby={headingId}>
        <h2 id={headingId} className={cards.cardTitle} tabIndex={-1}>
          Affidavit
        </h2>
        <ProblemMessage error={error} action="Could not load the arrest's affidavits" />
      </section>
    );
  if (!data) return null;

  const gone = editing !== undefined && !data.affidavits.some((a) => a.id === editing.id);
  const all = gone ? [...data.affidavits, editing] : data.affidavits;
  const mayStart = data.canWrite && !data.notOffered;
  const writeFirst = (
    <Button onPress={() => void start()} isPending={starting}>
      <FilePlus2 aria-hidden="true" />
      Write the affidavit
    </Button>
  );
  const problemMessage = problem !== undefined && (
    <ProblemMessage error={problem} action="Could not start the affidavit" onDismiss={() => setProblem(undefined)} />
  );

  if (all.length === 0) {
    if (!data.canWrite) return null;
    return (
      <section className={`${cards.card} ${styles.none}`} aria-labelledby={headingId}>
        <h2 ref={heading} id={headingId} tabIndex={-1} className={styles.noneTitle}>
          {data.title}
        </h2>
        {mayStart ? writeFirst : <p className={cards.muted}>{data.notOffered}</p>}
        {said && (
          <p role="status" className={cards.muted}>
            {said}
          </p>
        )}
        {problemMessage}
      </section>
    );
  }

  // What still counts first, the newest on top; one that was replaced is folded away at the end.
  const newestFirst = [...all].sort((a, b) => b.number - a.number);
  const standing = newestFirst.filter((a) => a.state !== 'Replaced');
  const replaced = newestFirst.filter((a) => a.state === 'Replaced');
  const owner: NarrativeEditorOwner = {
    list: { queryKey: arrestKeys.affidavits(arrestId) },
    noun: 'arrest',
    alsoInvalidates: [['cases', 'detail']],
    // The agency's narrative templates that are for every report.
    offenseCodes: [],
  };
  const shared = { arrestId, data, user, settings, onChanged: show };
  // A second one that corrects nothing: rare, and never beside one that is still being written.
  const another = mayStart && standing.every((a) => a.state !== 'Draft') && (
    <Button variant="quiet" onPress={() => void start()} isPending={starting}>
      <FilePlus2 aria-hidden="true" />
      Write another affidavit
    </Button>
  );
  const sworn = (affidavit: ArrestAffidavit) => (
    <SwornAffidavit
      {...shared}
      affidavit={affidavit}
      onReplace={
        mayStart && !affidavit.replacedByNumber && editing === undefined ? () => void start(affidavit) : undefined
      }
      isStarting={starting}
      onCorrected={() => setSaid(`The marking of affidavit ${affidavit.number} is corrected.`)}
      also={affidavit.id === standing.at(-1)?.id && another}
    />
  );

  return (
    <section className={cards.card} aria-labelledby={headingId}>
      <h2 ref={heading} id={headingId} tabIndex={-1} className={cards.cardTitle}>
        {data.title}
      </h2>
      {error && <ProblemMessage error={error} action="Could not refresh the affidavits; showing the last ones read" />}
      {/* A draft on what is a juvenile's arrest now says so itself. */}
      {data.notOffered && standing.every((a) => a.cannotPrint !== data.notOffered) && (
        <p className={cards.muted}>{data.notOffered}</p>
      )}
      {said && (
        <StatusMessage kind="success" dismissible onDismiss={() => setSaid(undefined)}>
          {said}
        </StatusMessage>
      )}
      {problemMessage}
      <ol className={styles.list} aria-label="Affidavits">
        {standing.map((affidavit) => (
          <li key={affidavit.id}>
            {editing?.id === affidavit.id ? (
              <NarrativeEditor
                narrative={affidavit.statement}
                gone={gone}
                owner={owner}
                timeoutSeconds={settings.narrativeLockTimeoutSeconds}
                hotkeys={settings.hotkeys}
                user={user}
                onActivity={noActivity}
                textLabel="Statement"
                onDone={() => {
                  setEditing(undefined);
                  const back = `affidavit-${affidavit.id}`;
                  focusWhenPresent(() => document.getElementById(back) ?? heading.current);
                }}
              />
            ) : affidavit.state === 'Draft' ? (
              <DraftAffidavit
                {...shared}
                affidavit={affidavit}
                isArrestingOfficer={arrestingOfficerId === user.userId}
                hasUnsavedChanges={hasUnsavedChanges}
                onWrite={editing === undefined ? () => setEditing(affidavit) : undefined}
                onDeleted={() => {
                  setSaid(`Affidavit ${affidavit.number} is deleted.`);
                  focusAfterDialog(() => heading.current);
                }}
                onSworn={() =>
                  setSaid(
                    `Affidavit ${affidavit.number} is marked as ${isDeclared(affidavit) ? 'signed' : 'sworn'}. Its text is locked.`,
                  )
                }
              />
            ) : (
              sworn(affidavit)
            )}
          </li>
        ))}
        {replaced.map((affidavit) => (
          <li key={affidavit.id}>
            <details>
              <summary>
                Affidavit {affidavit.number}, replaced by affidavit {affidavit.replacedByNumber}
              </summary>
              {sworn(affidavit)}
            </details>
          </li>
        ))}
      </ol>
    </section>
  );
}

/** It ends with a declaration: signed under penalty of perjury, not sworn to. */
const isDeclared = (affidavit: ArrestAffidavit) => affidavit.form === Declaration;

/** Writing here renews no lock but the statement's own: the arrest's is not asked for. */
const noActivity = () => {};

interface AffidavitProps {
  arrestId: string;
  data: ArrestAffidavits;
  affidavit: ArrestAffidavit;
  user: CurrentUser;
  settings: AgencySettings;
  onChanged: (now: ArrestAffidavits | undefined) => Promise<void>;
}

function Title({ affidavit, children }: { affidavit: ArrestAffidavit; children?: ReactNode }) {
  return (
    <header className={styles.header}>
      <h3 id={`affidavit-${affidavit.id}`} tabIndex={-1} className={styles.title}>
        Affidavit {affidavit.number}
      </h3>
      <StatusBadge
        status={affidavit.state === 'Sworn' && isDeclared(affidavit) ? 'Declared' : affidavit.state}
        looksLike={affidavit.state === 'Sworn' ? 'Closed' : affidavit.state === 'Replaced' ? 'Archived' : 'Draft'}
      />
      {affidavit.replacesNumber && <span className={cards.muted}>Replaces affidavit {affidavit.replacesNumber}</span>}
      <div className={styles.actions}>{children}</div>
    </header>
  );
}

function Statement({ affidavit }: { affidavit: ArrestAffidavit }) {
  const { statement } = affidavit;
  return (
    <>
      <p className={styles.text}>{statement.content || <StandIn>Nothing written yet.</StandIn>}</p>
      {/* Roadmap 1.27: text shown with a victim's details replaced can't be changed by this reader. */}
      {statement.textWithheld && <p className={cards.muted}>{textWithheldHint}</p>}
      <PseudonymCorrection
        corrected={statement.contentWithPseudonym}
        editing={false}
        changed={false}
        onApply={() => {}}
      />
    </>
  );
}

const chargeLabel = (line: ArrestAffidavits['chargeLines'][number]) =>
  [line.offense, [line.statute, line.level].filter(Boolean).join(', ')].filter(Boolean).join(' · ');

interface Choices {
  chargeLineIds: readonly string[];
  affiantIsWriter: boolean;
  form: string | null;
}

/**
 * The charges ticked, the affiant and the closing words, each saved as it is chosen. One save is on its way at a time, and
 * what was chosen meanwhile goes with the next, so quick ticks never overtake each other.
 */
function useChoices({ arrestId, affidavit, onChanged }: Pick<AffidavitProps, 'arrestId' | 'affidavit' | 'onChanged'>) {
  const [wanted, setWanted] = useState<Choices>();
  const [problem, setProblem] = useState<unknown>();
  const next = useRef<Choices>(undefined);
  const sending = useRef(false);
  const choices: Choices = wanted ?? {
    chargeLineIds: affidavit.chargeLineIds,
    affiantIsWriter: affidavit.affiantIsWriter,
    form: affidavit.ownForm,
  };
  const send = async () => {
    if (sending.current) return;
    sending.current = true;
    try {
      while (next.current) {
        const body = next.current;
        next.current = undefined;
        try {
          const now = await saveAffidavitChoices(arrestId, affidavit.id, {
            ...body,
            chargeLineIds: [...body.chargeLineIds],
          });
          if (!next.current) await onChanged(now);
        } catch (e) {
          // What is on file is shown again, with why the choice was refused. A choice made from here on is saved like any other.
          next.current = undefined;
          setWanted(undefined);
          setProblem(e);
          await onChanged(undefined);
        }
      }
    } finally {
      sending.current = false;
      setWanted(undefined);
    }
  };
  const choose = (change: Partial<Choices>) => {
    const all = { ...(next.current ?? choices), ...change };
    next.current = all;
    setWanted(all);
    setProblem(undefined);
    void send();
  };
  return { choices, choose, saving: wanted !== undefined, problem, dismiss: () => setProblem(undefined) };
}

function DraftAffidavit({
  arrestId,
  data,
  affidavit,
  user,
  settings,
  isArrestingOfficer,
  hasUnsavedChanges,
  onWrite,
  onChanged,
  onDeleted,
  onSworn,
}: AffidavitProps & {
  isArrestingOfficer: boolean;
  hasUnsavedChanges: boolean;
  /** Opens the statement's editor; left out while another one is open. */
  onWrite: (() => void) | undefined;
  onDeleted: () => void;
  onSworn: () => void;
}) {
  const { statement } = affidavit;
  const { choices, choose, saving, problem, dismiss } = useChoices({ arrestId, affidavit, onChanged });
  const [asking, setAsking] = useState<'delete' | 'sworn'>();
  const [deleteProblem, setDeleteProblem] = useState<unknown>();
  const mayWrite = data.canWrite;
  const heldByOther = statement.isLocked && statement.lockedByUserId !== user.userId;
  const written = Boolean(statement.content.trim());
  const when = (utc: string) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);
  // Null where this reader may not print it, or some part of it.
  const mayPrint = affidavit.missing !== null;
  const toSign = affidavit.prints.filter((p) => p.isCurrent === true);
  const toOpen = affidavit.prints.filter((p) => p.canOpen);
  const outdated = mayPrint && affidavit.prints.length > 0 && toSign.length === 0;
  const ticked = new Set(choices.chargeLineIds);
  const remove = async () => {
    setAsking(undefined);
    setDeleteProblem(undefined);
    try {
      await deleteNarrative(statement.id);
      onDeleted();
      await onChanged(undefined);
    } catch (e) {
      setDeleteProblem(e);
    }
  };

  return (
    <article aria-labelledby={`affidavit-${affidavit.id}`} className={styles.affidavit}>
      <Title affidavit={affidavit}>
        {heldByOther && <span className={cards.muted}>Being edited</span>}
        {mayWrite && onWrite && !statement.textWithheld && (
          <Button variant={written ? 'secondary' : 'primary'} onPress={onWrite}>
            <Pencil aria-hidden="true" />
            {written ? 'Edit the statement' : 'Write the statement'}
          </Button>
        )}
        {mayWrite && hasPermission(user, Permissions.recordsDelete) && (
          <Button variant="quiet" onPress={() => setAsking('delete')} isDisabled={heldByOther}>
            <Trash2 aria-hidden="true" />
            Delete <span className="sr-only">affidavit {affidavit.number}</span>
          </Button>
        )}
      </Title>
      <Statement affidavit={affidavit} />
      {written && (
        <p className={cards.muted}>
          {writtenLine(
            statement,
            when(statement.createdAtUtc),
            statement.updatedAtUtc !== statement.createdAtUtc ? when(statement.updatedAtUtc) : undefined,
          )}
        </p>
      )}
      {data.chargeLines.length > 0 && (
        <fieldset className={styles.charges}>
          <legend>Charges it alleges</legend>
          {data.chargeLines.map((line) => (
            <CheckboxField
              key={line.lineId}
              label={chargeLabel(line)}
              isSelected={ticked.has(line.lineId)}
              isReadOnly={!mayWrite}
              onChange={(on) =>
                choose({
                  chargeLineIds: data.chargeLines
                    .map((l) => l.lineId)
                    .filter((id) => (id === line.lineId ? on : ticked.has(id))),
                })
              }
            />
          ))}
        </fieldset>
      )}
      <div className={styles.affiant}>
        <dl className={cards.facts}>
          <dt>Affiant</dt>
          <Dd standIn={!affidavit.affiant}>{affidavit.affiant ?? 'Not named'}</Dd>
        </dl>
        {mayWrite && (!isArrestingOfficer || choices.affiantIsWriter) && (
          <CheckboxField
            label={
              affidavit.affiantIsWriter && affidavit.affiantUserId !== user.userId
                ? 'The affiant is not the arresting officer'
                : data.arrestingOfficer
                  ? `I am the affiant, not ${data.arrestingOfficer}`
                  : 'I am the affiant'
            }
            isSelected={choices.affiantIsWriter}
            onChange={(affiantIsWriter) => choose({ affiantIsWriter })}
          />
        )}
      </div>
      {mayWrite && data.writerChoosesForm && (
        <ChoiceField
          label="It ends with"
          options={[
            { id: Declaration, label: 'A declaration under penalty of perjury' },
            { id: 'Oath', label: 'An oath before somebody else' },
          ]}
          value={choices.form ?? data.agencyForm}
          onChange={(form) => choose({ form: form === data.agencyForm ? null : form })}
        />
      )}
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not save the choice" onDismiss={dismiss} />
      )}
      {deleteProblem !== undefined && (
        <ProblemMessage
          error={deleteProblem}
          action="Could not delete the affidavit"
          onDismiss={() => setDeleteProblem(undefined)}
        />
      )}
      {affidavit.cannotPrint && <StatusMessage kind="warning">{affidavit.cannotPrint}</StatusMessage>}
      {affidavit.missing !== null && affidavit.missing.length > 0 && (
        <StatusMessage kind="warning" title="Check before printing">
          <ul className={styles.missing}>
            {affidavit.missing.map((what) => (
              <li key={what}>{what}</li>
            ))}
          </ul>
        </StatusMessage>
      )}
      {outdated && (
        <StatusMessage kind="info">
          It has changed since it was last printed. Print it again, and have that print signed.
        </StatusMessage>
      )}
      {hasUnsavedChanges && mayWrite && mayPrint && (
        <p className={cards.muted}>A print reads the saved arrest, without the changes not saved yet.</p>
      )}
      {mayWrite && !mayPrint && !affidavit.cannotPrint && (
        <p className={cards.muted}>
          Printing it needs permission to print records and to read all of it: the arrest, names, charges, the incident
          and its place.
        </p>
      )}
      {mayWrite && mayPrint && (
        <div className={styles.steps}>
          <DownloadPdfButton
            inline
            isPrimary={written && toSign.length === 0}
            isDisabled={saving}
            label={affidavit.printsAsDraft ? 'Print a draft' : 'Print to sign'}
            busyLabel="Preparing the affidavit…"
            failure="Could not print the affidavit"
            send={printAffidavit(arrestId, affidavit.id)}
            fallbackName="affidavit.pdf"
            note={
              affidavit.printsAsDraft
                ? 'It is marked DRAFT and is not one to sign.'
                : isDeclared(affidavit)
                  ? 'Sign it, then mark it as signed here.'
                  : 'Swear to it aloud before the person who gives the oath, sign it, and have them sign. Then mark it as sworn here.'
            }
            onDownloaded={() => void onChanged(undefined)}
          />
          {toSign.length > 0 && (
            <Button variant="primary" onPress={() => setAsking('sworn')} isDisabled={saving}>
              <Stamp aria-hidden="true" />
              {isDeclared(affidavit) ? 'Mark as signed' : 'Mark as sworn'}
            </Button>
          )}
        </div>
      )}
      {toOpen.length > 0 && (
        <ul className={styles.prints} aria-label="Prints">
          {toOpen.map((print) => (
            <li key={print.fileId}>
              <span>
                Print <span className={cards.mono}>{print.outputNumber}</span>,{' '}
                {formatWallClock(print.printedAt.at, print.printedAt.zone, settings.timeDisplayFormat)}, by{' '}
                {print.printedBy}
                {print.isCurrent === false && ' (it says something else now)'}
              </span>
              <OpenPrint arrestId={arrestId} fileId={print.fileId} label={`Open print ${print.outputNumber}`} />
            </li>
          ))}
        </ul>
      )}
      <ConfirmDialog
        isOpen={asking === 'delete'}
        title={`Delete affidavit ${affidavit.number}?`}
        confirmLabel="Delete affidavit"
        onCancel={() => setAsking(undefined)}
        onConfirm={() => void remove()}
      >
        Its statement is removed from the arrest. A records administrator can restore it.
      </ConfirmDialog>
      <FormDialog
        isOpen={asking === 'sworn'}
        title={`Mark affidavit ${affidavit.number} as ${isDeclared(affidavit) ? 'signed' : 'sworn'}`}
        onCancel={() => setAsking(undefined)}
      >
        <AffidavitSigningForm
          arrestId={arrestId}
          affidavit={affidavit}
          titles={data.oathGiverTitles}
          oathNote={data.oathNote}
          zone={data.timeZoneId}
          settings={settings}
          prints={toSign}
          onCancel={() => setAsking(undefined)}
          onSaved={async (now) => {
            setAsking(undefined);
            onSworn();
            focusAfterDialog(() => document.getElementById(`affidavit-${affidavit.id}`));
            await onChanged(now);
          }}
        />
      </FormDialog>
    </article>
  );
}

const OpenPrint = ({ arrestId, fileId, label }: { arrestId: string; fileId: string; label: string }) => (
  <DownloadPdfButton
    inline
    label={label}
    busyLabel="Opening…"
    failure="Could not open the print"
    send={affidavitPrintFile(arrestId, fileId)}
    fallbackName="affidavit.pdf"
  />
);

function SwornAffidavit({
  arrestId,
  data,
  affidavit,
  settings,
  onReplace,
  isStarting,
  onChanged,
  onCorrected,
  also,
}: AffidavitProps & {
  /** Starts the one that corrects it; left out where one is written already, or this reader may not. */
  onReplace: (() => void) | undefined;
  isStarting: boolean;
  onCorrected: () => void;
  /** What stands after its own buttons, on the same line. */
  also: ReactNode;
}) {
  const [correcting, setCorrecting] = useState(false);
  const { sworn } = affidavit;
  if (!sworn) return null;
  const signed = affidavit.prints.find((p) => p.fileId === sworn.signedFileId);
  const time = (at: { at: string; zone: string }) => formatWallClock(at.at, at.zone, settings.timeDisplayFormat);
  const alleged = data.chargeLines.filter((l) => affidavit.chargeLineIds.includes(l.lineId));
  return (
    <article aria-labelledby={`affidavit-${affidavit.id}`} className={styles.affidavit}>
      <Title affidavit={affidavit}>
        {/* The PDF as it was printed: the signatures are on the paper alone. */}
        {signed?.canOpen && (
          <OpenPrint arrestId={arrestId} fileId={signed.fileId} label="Open the print that was signed" />
        )}
      </Title>
      <dl className={cards.facts}>
        <dt>{isDeclared(affidavit) ? 'Declared' : 'Sworn'}</dt>
        <Dd>{time(sworn.swornAt)}</Dd>
        {sworn.oathGiverName && (
          <>
            <dt>Before</dt>
            <Dd>{[sworn.oathGiverName, sworn.oathGiverTitle].filter(Boolean).join(', ')}</Dd>
          </>
        )}
        {sworn.declarationCounty && (
          <>
            <dt>County</dt>
            <Dd>{sworn.declarationCounty}</Dd>
          </>
        )}
        <dt>Affiant</dt>
        <Dd standIn={!affidavit.affiant}>{affidavit.affiant ?? 'Not named'}</Dd>
        {alleged.length > 0 && (
          <>
            <dt>Charges</dt>
            <Dd>{alleged.map(chargeLabel).join('; ')}</Dd>
          </>
        )}
      </dl>
      <details>
        <summary>Statement</summary>
        <Statement affidavit={affidavit} />
      </details>
      <p className={cards.muted}>
        Marked by {sworn.markedBy}, {time(sworn.markedAt)}
        {sworn.correctedAt &&
          ` · corrected by ${sworn.correctedBy ?? 'an unknown user'}, ${time(sworn.correctedAt)}: ${sworn.correctionReason ?? ''}`}
      </p>
      {sworn.first && (
        <p className={cards.muted}>
          First marked: {time(sworn.first.swornAt)}
          {sworn.first.oathGiverName &&
            `, before ${[sworn.first.oathGiverName, sworn.first.oathGiverTitle].filter(Boolean).join(', ')}`}
          {sworn.first.declarationCounty && `, county ${sworn.first.declarationCounty}`}
        </p>
      )}
      {!sworn.signedFileId && <p className={cards.muted}>The print that was signed is no longer kept.</p>}
      {affidavit.state === 'Sworn' && affidavit.replacedByNumber && (
        <p className={cards.muted}>Affidavit {affidavit.replacedByNumber} is being written to replace it.</p>
      )}
      {data.canWrite && (
        <div className={styles.next}>
          {onReplace && (
            <Button onPress={onReplace} isPending={isStarting}>
              <FilePlus2 aria-hidden="true" />
              Write a replacement
            </Button>
          )}
          <Button variant="quiet" onPress={() => setCorrecting(true)}>
            <Pencil aria-hidden="true" />
            Correct the marking
          </Button>
          {also}
        </div>
      )}
      <FormDialog
        isOpen={correcting}
        title={`Correct the marking of affidavit ${affidavit.number}`}
        onCancel={() => setCorrecting(false)}
      >
        <AffidavitSigningForm
          arrestId={arrestId}
          affidavit={affidavit}
          titles={data.oathGiverTitles}
          oathNote={data.oathNote}
          zone={data.timeZoneId}
          settings={settings}
          onCancel={() => setCorrecting(false)}
          onSaved={async (now) => {
            setCorrecting(false);
            onCorrected();
            await onChanged(now);
          }}
        />
      </FormDialog>
    </article>
  );
}
