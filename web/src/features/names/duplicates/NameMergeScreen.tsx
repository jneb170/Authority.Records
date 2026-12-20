// Merging two Master Name Index entries (classic retirement B9; the Blazor NameMerge page, LEITSC section 2, phase 2c).
// The reviewer (name.merge) enters two record numbers, or arrives with them from the possible duplicate queue or a
// name's profile, sees both side by side (POST /names/merge-preview), picks the record that survives and, field by
// field, the value it keeps, gives a reason and confirms. Everything linked to the other record moves to the survivor in
// every agency of the jurisdiction; the other record is kept read only and its number leads to the survivor. The merge can
// be undone from either name's merge history. The server decides what may be merged and takes the names' locks; this
// screen only shows what it says (its problems, the counts it gives, the SSN masked).
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { Radio, RadioGroup, Label } from 'react-aria-components';
import { ExternalLink, GitMerge, Search } from 'lucide-react';
import { ApiProblem } from '../../../api/problems';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { ConfirmDialog } from '../../../components/ConfirmDialog';
import { TextField } from '../../../components/fields';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import { PageHeader } from '../../../components/PageHeader';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { useUnsavedGuard } from '../../../components/useUnsavedGuard';
import { reasonMaxLength } from '../merges/mergesApi';
import { birthDate } from './duplicateText';
import {
  duplicateKeys,
  mergeNames,
  mergePreviewQuery,
  type MergeField,
  type MergePreview,
  type MergeResult,
  type MergeSide,
} from './duplicatesApi';
import type { MergeSearch } from './duplicatesSearch';
import { EvidenceList } from './Evidence';
import {
  contactsLeftText,
  defaultSurvivor,
  fieldsFromRetired,
  involvementsLeftText,
  linkedCounts,
  mergeResultText,
  otherSide,
  ownCounts,
  pickOf,
  recordNumberOf,
  sideOf,
  type FieldPicks,
  type SideKey,
} from './mergeChoices';
import namesStyles from '../names.module.css';
import styles from './duplicates.module.css';

export function NameMergeScreen({ search }: { search: MergeSearch }) {
  const user = useCurrentUser();
  const { first, second } = search;
  // The numbers typed; the address holds the two compared. The address changing from outside (Back, a link) shows its
  // numbers again.
  const [texts, setTexts] = useState<Texts>({ first: first?.toString() ?? '', second: second?.toString() ?? '' });
  const [addressShown, setAddressShown] = useState({ first, second });
  if (addressShown.first !== first || addressShown.second !== second) {
    setAddressShown({ first, second });
    setTexts({ first: first?.toString() ?? '', second: second?.toString() ?? '' });
  }
  const [rounds, setRounds] = useState(0);
  // As numbers, so "010005" is 10005, as Compare reads it.
  const numbersChanged = recordNumberOf(texts.first) !== first || recordNumberOf(texts.second) !== second;

  useEffect(() => {
    document.title = 'Merge names — Authority Records';
  }, []);

  return (
    <>
      <nav aria-label="Breadcrumb" className={namesStyles.breadcrumb}>
        <ol>
          {hasPermission(user, Permissions.nameRead) && (
            <li>
              <Link to="/names">Names</Link>
            </li>
          )}
          <li>
            <Link to="/names/duplicates">Possible duplicates</Link>
          </li>
          <li aria-current="page">Merge</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow="Names"
        title="Merge names"
        meta="Combine two records of the same person or business. Reports keep what they recorded at the time; only their link moves."
      />
      <CompareForm
        first={first}
        second={second}
        texts={texts}
        setTexts={setTexts}
        onCompareAgain={() => setRounds((n) => n + 1)}
      />
      {first !== undefined && second !== undefined && (
        // A new pair starts afresh: its survivor, choices, reason and result are its own.
        <MergePair
          key={`${first}-${second}`}
          first={first}
          second={second}
          round={rounds}
          numbersChanged={numbersChanged}
        />
      )}
    </>
  );
}

type Texts = { first: string; second: string };

/** The two record numbers; Compare puts them in the address, so the comparison can be bookmarked and Back returns. */
function CompareForm({
  first,
  second,
  texts,
  setTexts,
  onCompareAgain,
}: {
  first: number | undefined;
  second: number | undefined;
  texts: Texts;
  setTexts: (update: (t: Texts) => Texts) => void;
  onCompareAgain: () => void;
}) {
  const navigate = useNavigate({ from: '/names/merge' });
  const queryClient = useQueryClient();
  const { first: firstText, second: secondText } = texts;
  const [errors, setErrors] = useState<{ first?: string; second?: string }>({});
  // The address changed from outside (Back, a link): the fields show its numbers (the screen resets them) and no error.
  const [shown, setShown] = useState({ first, second });
  if (shown.first !== first || shown.second !== second) {
    setShown({ first, second });
    setErrors({});
  }

  const submit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const a = recordNumberOf(firstText);
    const b = recordNumberOf(secondText);
    const found = {
      first: a === undefined ? 'Enter a name record number.' : undefined,
      second: b === undefined ? 'Enter the other name record number.' : undefined,
    };
    setErrors(found);
    if (a === undefined || b === undefined) {
      document.getElementById(found.first ? 'merge-first' : 'merge-second')?.focus();
      return;
    }
    // The same two again: compared afresh (another user may have released or changed one since, or they were just
    // merged).
    if (a === first && b === second) {
      onCompareAgain();
      void queryClient.invalidateQueries({ queryKey: duplicateKeys.preview(a, b) });
    } else void navigate({ search: { first: a, second: b } });
  };

  return (
    <form noValidate aria-label="Names to compare" onSubmit={submit} className={`${styles.card} ${styles.compare}`}>
      <TextField
        id="merge-first"
        label="Name record number"
        isRequired
        inputMode="numeric"
        enterKeyHint="next"
        spellCheck={false}
        maxLength={16}
        value={firstText}
        onChange={(v) => {
          setTexts((t) => ({ ...t, first: v }));
          setErrors((e) => ({ ...e, first: undefined }));
        }}
        error={errors.first}
      />
      <TextField
        id="merge-second"
        label="Other record number"
        isRequired
        inputMode="numeric"
        enterKeyHint="go"
        spellCheck={false}
        maxLength={16}
        value={secondText}
        onChange={(v) => {
          setTexts((t) => ({ ...t, second: v }));
          setErrors((e) => ({ ...e, second: undefined }));
        }}
        error={errors.second}
      />
      <Button type="submit">
        <Search aria-hidden="true" />
        Compare
      </Button>
    </form>
  );
}

function MergePair({
  first,
  second,
  round,
  numbersChanged,
}: {
  first: number;
  second: number;
  /** Counts the reviewer's Compare of these same two: after a merge, it shows them compared afresh. */
  round: number;
  /** The record number fields no longer say these two: nothing is merged until they are compared. */
  numbersChanged: boolean;
}) {
  const user = useCurrentUser();
  const canOpenNames = hasPermission(user, Permissions.nameRead);
  const queryClient = useQueryClient();
  const [result, setResult] = useState<MergeResult>();
  // Once merged, the two are not compared again until the reviewer asks: the retired one would only say it has been
  // merged.
  const { data: preview, error } = useQuery({ ...mergePreviewQuery(first, second), enabled: !result });
  const [survivorChoice, setSurvivorChoice] = useState<SideKey>();
  const [picks, setPicks] = useState<FieldPicks>({});
  const [reason, setReason] = useState('');
  const [reasonError, setReasonError] = useState<string>();
  const [confirming, setConfirming] = useState(false);
  const resultRef = useRef<HTMLDivElement>(null);
  const mergeButtonRef = useRef<HTMLButtonElement>(null);
  const [seenRound, setSeenRound] = useState(round);
  if (seenRound !== round) {
    setSeenRound(round);
    if (result) {
      setResult(undefined);
      setSurvivorChoice(undefined);
      setPicks({});
      setReason('');
      setReasonError(undefined);
    }
  }

  const merge = useMutation({
    mutationFn: mergeNames,
    onSuccess: async (done) => {
      setResult(done);
      focusWhenPresent(() => resultRef.current);
      // Every record linked to the retired name moved: whatever was read of names, records and queues is read again, but
      // the two compared, which are not compared again until the reviewer asks (each comparison is an audited view). Every
      // other comparison kept is dropped too: one holding either name would show it as before the merge.
      queryClient.removeQueries({ queryKey: duplicateKeys.previews });
      await queryClient.invalidateQueries();
    },
    onError: (e) => {
      const message = reasonMessage(e);
      if (message) {
        setReasonError(message);
        document.getElementById('merge-reason')?.focus();
      } else {
        // The confirmation closed while the button was disabled for the send: focus goes back to it, beside the problem.
        focusWhenPresent(() => (mergeButtonRef.current?.disabled === false ? mergeButtonRef.current : null));
      }
      // What stops the merge may have changed (a name taken for editing): the two are compared again.
      void queryClient.invalidateQueries({ queryKey: duplicateKeys.preview(first, second) });
    },
  });

  // A survivor chosen, a value picked or a reason typed is work not yet done: leaving asks first (not while merging,
  // nor after).
  const unsaved = !result && (survivorChoice !== undefined || Object.keys(picks).length > 0 || reason.trim() !== '');
  const asks = unsaved && !merge.isPending;
  const guard = useUnsavedGuard(unsaved, { shouldBlock: () => asks, beforeUnload: () => asks });

  if (result)
    return (
      <div ref={resultRef} tabIndex={-1}>
        <StatusMessage
          kind="success"
          title="Names merged."
          actions={
            <div className={styles.links}>
              {canOpenNames && (
                <Link
                  to="/names/by-number/$recordNumber"
                  params={{ recordNumber: String(result.survivorRecordNumber) }}
                  className="standaloneLink"
                >
                  Open No. {result.survivorRecordNumber}
                </Link>
              )}
              <Link to="/names/duplicates" className="standaloneLink">
                Back to possible duplicates
              </Link>
            </div>
          }
        >
          <p>{mergeResultText(result)}</p>
          {involvementsLeftText(result) && <p>{involvementsLeftText(result)}</p>}
          {contactsLeftText(result) && <p>{contactsLeftText(result)}</p>}
        </StatusMessage>
      </div>
    );

  if (error && !preview) {
    if (error instanceof ApiProblem && error.status === 404)
      return (
        <StatusMessage kind="warning">One of those numbers is not a name record in your jurisdiction.</StatusMessage>
      );
    return <ProblemMessage error={error} action="Could not compare the two names" />;
  }
  if (!preview)
    return (
      <p className={styles.muted} role="status">
        Comparing…
      </p>
    );

  const survivor = survivorChoice ?? defaultSurvivor(preview);
  const retired = otherSide(survivor);
  const kept = sideOf(preview, survivor);
  const leaving = sideOf(preview, retired);
  const chooseSurvivor = (side: SideKey) => {
    // As the Blazor page: a new survivor starts from its own defaults.
    setSurvivorChoice(side);
    setPicks({});
  };
  const send = () => {
    setConfirming(false);
    if (!reason.trim()) {
      setReasonError('Give a reason for merging the names.');
      document.getElementById('merge-reason')?.focus();
      return;
    }
    merge.mutate({
      survivorNameId: kept.nameId,
      retiredNameId: leaving.nameId,
      fieldsFromRetired: fieldsFromRetired(preview.fields, survivor, picks),
      reason: reason.trim(),
      // The preview finds the queue's pair for these two names, whichever way the screen was opened.
      duplicateCandidateId: preview.duplicateCandidateId ?? null,
    });
  };

  return (
    <div className={styles.stack}>
      {error && <ProblemMessage error={error} action="Could not compare the two names again" />}
      {preview.problems.map((p) => (
        <StatusMessage key={p} kind="warning">
          {p}
        </StatusMessage>
      ))}

      <RadioGroup
        value={survivor}
        onChange={(v) => chooseSurvivor(v as SideKey)}
        className={styles.card}
        orientation="horizontal"
      >
        <Label className={styles.legend}>Which record survives?</Label>
        <div className={styles.survivors}>
          {(['first', 'second'] as const).map((key) => (
            <SurvivorChoice key={key} value={key} side={sideOf(preview, key)} survives={key === survivor} />
          ))}
        </div>
        {canOpenNames && (
          <div className={styles.links}>
            {[preview.first, preview.second].map((s, i) => (
              <a
                // The two sides are the same name when the same number was entered twice (the preview says so).
                key={i}
                href={`/app/names/by-number/${s.recordNumber}`}
                target="_blank"
                rel="noreferrer"
                className="standaloneLink"
              >
                Open No. {s.recordNumber}
                <ExternalLink aria-hidden="true" width="0.9em" height="0.9em" />
                <span className="sr-only"> (opens in a new tab)</span>
              </a>
            ))}
          </div>
        )}
      </RadioGroup>

      {preview.evidence.length > 0 && (
        <section className={styles.card} aria-labelledby="merge-evidence">
          <h2 id="merge-evidence" className={styles.cardTitle}>
            Why they may be the same{preview.score != null ? ` (score ${preview.score})` : ''}
          </h2>
          <EvidenceList evidence={preview.evidence} label="Evidence" />
        </section>
      )}

      <section className={styles.card} aria-labelledby="merge-fields">
        <h2 id="merge-fields" className={styles.cardTitle}>
          Fields that differ
        </h2>
        {preview.fields.length === 0 ? (
          <p className={styles.muted}>The two records hold the same values in every field.</p>
        ) : (
          <>
            <p className={styles.muted}>
              Choose the value the surviving record keeps. A name or date of birth that is no longer primary is kept as
              an alias or another date of birth, and the retired record keeps all of its own values.
            </p>
            <ul className={styles.fields}>
              {preview.fields.map((f) => (
                <FieldChoice
                  key={f.key}
                  field={f}
                  preview={preview}
                  value={pickOf(f, survivor, picks)}
                  onChange={(side) => setPicks((p) => ({ ...p, [f.key]: side }))}
                />
              ))}
            </ul>
          </>
        )}
      </section>

      <section className={styles.card} aria-labelledby="merge-what">
        <h2 id="merge-what" className={styles.cardTitle}>
          What happens
        </h2>
        <ul className={styles.what}>
          <li>
            Every arrest, citation, filing, report involvement, photo, employer entry and organization contact entry
            linked to No. {leaving.recordNumber} moves to No. {kept.recordNumber}, in every agency of the jurisdiction.
          </li>
          <li>
            Aliases, other dates of birth, identifiers, scars, marks and tattoos, addresses, emails, employers and an
            organization&rsquo;s contacts move too, unless No. {kept.recordNumber} already has them.
          </li>
          {kept.nameType === 'Business' && (
            <li>
              The merge is refused if the organization type it keeps does not hold one of the contacts&rsquo; roles: a
              school, a club, a religious organization, an &ldquo;other&rdquo; one or one with no type holds building
              contacts only.
            </li>
          )}
          <li>
            No. {leaving.recordNumber} is kept read only. Its number still opens and leads to No. {kept.recordNumber}.
          </li>
          <li>The merge can be undone from either record&rsquo;s merge history.</li>
        </ul>
        <TextField
          id="merge-reason"
          className={styles.reason}
          label="Reason for merging"
          isRequired
          multiline
          rows={2}
          maxLength={reasonMaxLength}
          value={reason}
          onChange={(v) => {
            setReason(v);
            setReasonError(undefined);
          }}
          error={reasonError}
          placeholder="e.g. Same SID and date of birth; booking photo matches."
          description="Kept with the merge, and shown in both records' merge history."
        />
        {merge.isError && !reasonMessage(merge.error) && (
          <ProblemMessage error={merge.error} action="Could not merge the names" onDismiss={() => merge.reset()} />
        )}
        {numbersChanged && (
          <p className={styles.muted} id="merge-numbers-changed">
            The record numbers above are not the two shown here. Press Compare to compare them, or put back No. {first}{' '}
            and No. {second} to merge these.
          </p>
        )}
        <div className={styles.formActions}>
          <Button
            ref={mergeButtonRef}
            variant="danger"
            isDisabled={!preview.canMerge || merge.isPending || numbersChanged}
            aria-describedby={numbersChanged ? 'merge-numbers-changed' : undefined}
            onPress={() => {
              if (!reason.trim()) {
                setReasonError('Give a reason for merging the names.');
                document.getElementById('merge-reason')?.focus();
                return;
              }
              merge.reset();
              setConfirming(true);
            }}
          >
            <GitMerge aria-hidden="true" />
            {merge.isPending ? 'Merging…' : `Merge No. ${leaving.recordNumber} into No. ${kept.recordNumber}`}
          </Button>
        </div>
      </section>

      <ConfirmDialog
        isOpen={confirming}
        title="Merge names?"
        confirmLabel="Merge"
        onCancel={() => setConfirming(false)}
        onConfirm={send}
      >
        Merge No. {leaving.recordNumber} into No. {kept.recordNumber}? Everything linked to No. {leaving.recordNumber}{' '}
        moves to No. {kept.recordNumber}, in every agency of the jurisdiction.
      </ConfirmDialog>
      {guard.status === 'blocked' && (
        <ConfirmDialog
          isOpen
          title="Leave without merging?"
          confirmLabel="Leave"
          cancelLabel="Stay"
          onConfirm={() => guard.proceed()}
          onCancel={() => guard.reset()}
        >
          The two names have not been merged: the choices and reason you entered are lost.
        </ConfirmDialog>
      )}
    </div>
  );
}

function SurvivorChoice({ value, side, survives }: { value: SideKey; side: MergeSide; survives: boolean }) {
  const linked = linkedCounts(side);
  const dob = birthDate(side.dateOfBirth);
  return (
    <Radio value={value} className={styles.survivor}>
      <span className={styles.radioDot} aria-hidden="true" />
      <span className={styles.survivorText}>
        <strong>
          Keep No. {side.recordNumber}{' '}
          <span className={`${styles.badge} ${survives ? styles.badgeKept : ''}`}>
            {survives ? 'Survives' : 'Retired'}
          </span>
        </strong>
        <span>
          {side.displayName}
          {dob && <span className={styles.muted}> · born {dob}</span>}
        </span>
        <span className={styles.muted} data-merge-counts={side.recordNumber}>
          {/* Only the record types the reviewer can read (roadmap 1.3): a withheld count is null and not shown. */}
          {linked && `In your agency: ${linked}. `}
          {ownCounts(side)}.
        </span>
      </span>
    </Radio>
  );
}

function FieldChoice({
  field,
  preview,
  value,
  onChange,
}: {
  field: MergeField;
  preview: MergePreview;
  value: SideKey;
  onChange: (side: SideKey) => void;
}) {
  return (
    <li>
      <RadioGroup
        value={value}
        onChange={(v) => onChange(v as SideKey)}
        orientation="horizontal"
        className={styles.field}
      >
        <Label className={styles.fieldLabel}>{field.label}</Label>
        <div className={styles.fieldChoices}>
          {(['first', 'second'] as const).map((key) => {
            const display = key === 'first' ? field.firstDisplay : field.secondDisplay;
            return (
              <Radio key={key} value={key} className={styles.choice}>
                <span className={styles.radioDot} aria-hidden="true" />
                <span className={styles.choiceText}>
                  <span className={styles.muted}>No. {sideOf(preview, key).recordNumber}</span>
                  <span className={display == null ? styles.blank : undefined}>{display ?? '(blank)'}</span>
                </span>
              </Radio>
            );
          })}
        </div>
      </RadioGroup>
    </li>
  );
}

/** The server's validation message for the reason (a 400's `errors.Reason`), to show on the field. */
function reasonMessage(error: unknown): string | undefined {
  if (!(error instanceof ApiProblem) || !error.problem.errors) return undefined;
  const entry = Object.entries(error.problem.errors).find(([key]) => key.toLowerCase() === 'reason');
  return entry ? entry[1].join(' ') : undefined;
}
