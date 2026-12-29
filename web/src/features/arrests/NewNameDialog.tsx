// A new name from the new-arrest form (Documents/specs/web-arrests.md, "New arrest", item 1): last, first, middle,
// date of birth, sex and race, enough to choose the arrestee and stay in the form. Search before create: the name
// index is searched first (POST /names/matches, so nothing typed travels in a URL), and a match can be chosen instead.
// The create then carries the reviewed matches; the server's own duplicate check (409 name.possible-duplicate or
// name.duplicate-blocked) is shown with the Names screens' review panel. The full name record is completed on the
// Names screens later. The server decides; nothing here creates a name it refuses.
import { useEffect, useId, useLayoutEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { ModalOverlay } from '../../layout/actionSlot';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { SelectField, TextField } from '../../components/fields';
import { serverFieldKey } from '../../components/form';
import dialogStyles from '../../components/dialog.module.css';
import { createName, findMatches, type CreateNameRequest } from '../../api/names';
import { addLicenceAddress, type LicenceScan } from '../names/api';
import { calendarDate } from '../names/nameDisplay';
import {
  DuplicateReviewPanel,
  MatchCard,
  MatchList,
  duplicateProblem,
  type DuplicateReview,
  type MatchCandidate,
} from '../../components/DuplicateReview';
import { ArrestPicklists, picklistQuery } from './api';
import { nameLabel } from './ArresteePicker';
import styles from './arrests.module.css';
import { useReportUnsaved } from '../../components/useUnsavedGuard';

type Field = 'lastOrBusinessName' | 'firstName' | 'middleName' | 'dateOfBirth' | 'sexId' | 'raceId';

/** The card's fields that have a box of their own here (the server's labels). */
const inDialog = ['Last name', 'First name', 'Middle name', 'Date of birth', 'Sex', 'Race'];

/** How long a list or panel that has just appeared keeps its buttons from taking a press. */
export const settleMs = 400;

const labels: Record<Field, string> = {
  lastOrBusinessName: 'Last name',
  firstName: 'First name',
  middleName: 'Middle name',
  dateOfBirth: 'Date of birth',
  sexId: 'Sex',
  raceId: 'Race',
};

export interface ChosenName {
  id: string;
  label: string;
  dateOfBirth?: string | null | undefined;
  /** The name was made but the scanned card's address could not be added to it. */
  addressNotAdded?: boolean;
}

export interface NewNameDialogProps {
  /** What was typed in the arrestee search, as the last name to start from (never an identifier: searchTerm.ts). */
  typed: string;
  onCancel: () => void;
  /** A scanned licence to start from instead of the typed text (roadmap 2.1). */
  card?: ScannedCard | undefined;
  /** The person chosen: a match from the index, or the name just created, with their date of birth where it is known. */
  onChosen: (name: ChosenName) => void;
}

export interface ScannedCard {
  scan: LicenceScan;
  /** The user kept "add the card's address to the name". */
  addAddress: boolean;
}

/**
 * What was typed in the arrestee search, as a starting point: "Last, First Middle", or "First Middle Last", or one
 * word, taken as the last name. The user checks the fields before anything is searched or created.
 */
export function namePartsFromTyped(typed: string): { last: string; first: string; middle: string } {
  const text = typed.trim().replace(/\s+/g, ' ');
  if (text.includes(',')) {
    const [last = '', rest = ''] = text.split(',', 2).map((p) => p.trim());
    const [first = '', ...middle] = rest.split(' ').filter(Boolean);
    return { last, first, middle: middle.join(' ') };
  }
  const words = text.split(' ').filter(Boolean);
  if (words.length < 2) return { last: words[0] ?? '', first: '', middle: '' };
  return { last: words[words.length - 1] ?? '', first: words[0] ?? '', middle: words.slice(1, -1).join(' ') };
}

export function NewNameDialog({ typed, card, onCancel, onChosen }: NewNameDialogProps) {
  // Open only while shown: its fields count as unsaved input (classic B0, D17), with no prompt on leaving.
  useReportUnsaved(true);
  const queryClient = useQueryClient();
  const start = namePartsFromTyped(typed);
  const scan = card?.scan;
  const [values, setValues] = useState<Record<Field, string>>({
    lastOrBusinessName: scan ? (scan.lastName ?? '') : start.last,
    firstName: scan ? (scan.firstName ?? '') : start.first,
    middleName: scan ? (scan.middleName ?? '') : start.middle,
    dateOfBirth: calendarDate(scan?.dateOfBirth) ?? '',
    sexId: scan?.sexId ?? '',
    raceId: scan?.raceId ?? '',
  });
  // What the card gives that this dialog has no box for: saved with the name, and listed so it can be checked.
  const fromCard = scan && {
    suffixId: scan.suffixId ?? null,
    ethnicityId: scan.ethnicityId ?? null,
    heightInches: scan.heightInches ?? null,
    weightLbs: scan.weightLbs ?? null,
    eyeColorId: scan.eyeColorId ?? null,
    hairColorId: scan.hairColorId ?? null,
    driversLicenseNumber: scan.driversLicenseNumber ?? null,
    driversLicenseStateId: scan.driversLicenseStateId ?? null,
  };
  const listed = scan?.fields?.filter((f) => f.filled && !inDialog.includes(f.label)) ?? [];
  // Once the dialog is closed or a person chosen, an answer still on its way changes nothing.
  const done = useRef(false);
  // A search or create is out: no other person can be chosen and nothing closes until it answers.
  const busyNow = useRef(false);
  const matchesRef = useRef<HTMLDivElement>(null);
  const finish = (name: ChosenName) => {
    if (done.current) return;
    done.current = true;
    onChosen(name);
  };
  const cancel = () => {
    if (done.current) return;
    done.current = true;
    onCancel();
  };
  // An edit makes the last search and the server's duplicate check out of date: the next press searches again.
  const set = (f: Field) => (v: string) => {
    setValues((s) => ({ ...s, [f]: v }));
    setMatches(undefined);
    setDuplicate(undefined);
    // Nothing new is on screen to wait for.
    window.clearTimeout(settleTimer.current);
    setSettling(false);
    setErrors((e) => ({ ...e, [f]: undefined }));
  };
  const [errors, setErrors] = useState<Partial<Record<Field, string>>>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  // The index's answer to the search before create; undefined until it has run.
  const [matches, setMatches] = useState<MatchCandidate[]>();
  // The server's duplicate check, when it stopped the create.
  const [duplicate, setDuplicate] = useState<ReturnType<typeof duplicateProblem>>();
  // Focus goes to the list in the commit that shows it (a layout effect, not a frame later): the pressed button now
  // creates past these people, so a repeated key press must not land on it unseen.
  const shownMatches = matches !== undefined && matches.length > 0 && !duplicate;
  useLayoutEffect(() => {
    if (shownMatches) matchesRef.current?.focus();
  }, [shownMatches]);
  const matchesTitleId = useId();
  // The list or the review panel appears where the pointer is, so its buttons wait a moment before they take a
  // press: the second click of a double click on the button pressed must not choose a person nobody looked at.
  const [settling, setSettling] = useState(false);
  const settleTimer = useRef<number>(undefined);
  const settle = () => {
    setSettling(true);
    window.clearTimeout(settleTimer.current);
    settleTimer.current = window.setTimeout(() => setSettling(false), settleMs);
  };
  useEffect(() => () => window.clearTimeout(settleTimer.current), []);
  const [unreadable, setUnreadable] = useState<number>();
  const sexes = useQuery(picklistQuery(ArrestPicklists.sex));
  const races = useQuery(picklistQuery(ArrestPicklists.race));

  const person = () => ({
    nameType: 'Person' as const,
    // The server's defaults: an identified person; citizenship is completed on the Names screens.
    isUnidentified: false,
    lastOrBusinessName: values.lastOrBusinessName.trim(),
    firstName: values.firstName.trim() || null,
    dateOfBirth: values.dateOfBirth || null,
    sexId: values.sexId || null,
    ...(fromCard && {
      driversLicenseNumber: fromCard.driversLicenseNumber,
      driversLicenseStateId: fromCard.driversLicenseStateId,
    }),
  });

  const create = async (review: DuplicateReview | undefined) => {
    const body: CreateNameRequest = {
      ...fromCard,
      ...person(),
      middleName: values.middleName.trim() || null,
      raceId: values.raceId || null,
      isCitizen: false,
      // The matches the user saw and passed over, so the server's check knows they were reviewed.
      reviewedMatchNameIds: review?.reviewedMatchNameIds ?? (matches ?? []).map((m) => m.nameId),
      notDuplicateReason: review?.notDuplicateReason ?? null,
    };
    const created = await createName(body);
    void queryClient.invalidateQueries({ queryKey: ['names'] });
    // 201 or 200 (the agency's automatic linking chose an existing record): either way, the name the server returned.
    const answer = created as
      | {
          name?: { id?: string; dateOfBirth?: string | null } & Parameters<typeof nameLabel>[0];
          linkedToExisting?: boolean;
        }
      | undefined;
    const name = answer?.name;
    // The card's address, if kept. Only on a new record: an existing person is not changed from a scan.
    let addressNotAdded = false;
    if (name?.id && card?.addAddress && scan?.address && !answer?.linkedToExisting) {
      try {
        await addLicenceAddress(name.id, scan.address, scan.issueDate);
      } catch {
        addressNotAdded = true;
      }
    }
    if (name?.id) {
      finish({
        id: name.id,
        label: nameLabel(name),
        dateOfBirth: name.dateOfBirth,
        ...(addressNotAdded && { addressNotAdded }),
      });
    } else setUnreadable((created as { recordNumber?: number } | undefined)?.recordNumber ?? 0);
  };

  const run = async (step: () => Promise<void>) => {
    busyNow.current = true;
    setBusy(true);
    setProblem(undefined);
    try {
      await step();
    } catch (e) {
      const dup = duplicateProblem(e);
      if (dup) {
        setDuplicate(dup);
        settle();
      } else if (e instanceof ApiProblem && e.code === ProblemCodes.validation) {
        const placed: Partial<Record<Field, string>> = {};
        let rest = false;
        for (const [name, messages] of Object.entries(e.problem.errors ?? {})) {
          const field = (Object.keys(labels) as Field[]).find((f) => f.toLowerCase() === serverFieldKey(name));
          if (field) placed[field] = messages.join(' ');
          else rest = true;
        }
        setErrors(placed);
        if (rest) setProblem(e);
      } else {
        setProblem(e);
      }
    } finally {
      busyNow.current = false;
      setBusy(false);
    }
  };

  const submit = (event: FormEvent<HTMLFormElement>) => {
    // A portal inside the arrest's form in the React tree: keep this submit from reaching that form.
    event.preventDefault();
    event.stopPropagation();
    if (busyNow.current || unreadable !== undefined) return;
    if (!values.lastOrBusinessName.trim()) {
      setErrors({ lastOrBusinessName: 'Enter the last name.' });
      return;
    }
    setErrors({});
    void run(async () => {
      if (matches === undefined) {
        const found = await findMatches({ ...person(), maxResults: 5 }, new AbortController().signal);
        const candidates = (found as MatchCandidate[] | undefined) ?? [];
        if (candidates.length > 0) {
          setMatches(candidates);
          settle();
          return;
        }
        setMatches([]);
      }
      await create(undefined);
    });
  };

  const field = (f: Field, extra: { isRequired?: boolean; type?: 'text' | 'date' } = {}) => (
    <TextField
      id={`new-name-${f}`}
      label={labels[f]}
      value={values[f]}
      onChange={set(f)}
      error={errors[f]}
      // Read only while a search or create is out: it sends the values as they were when pressed.
      isReadOnly={busy}
      {...extra}
    />
  );
  const select = (f: 'sexId' | 'raceId', items: { id: string; label: string }[] | undefined) => (
    <SelectField
      id={`new-name-${f}`}
      label={labels[f]}
      options={[{ id: '', label: 'Not set' }, ...(items ?? [])]}
      selectedKey={values[f]}
      // Ignored while a search or create is out: it sends the values as they were when pressed.
      onSelectionChange={(k) => {
        if (!busyNow.current) set(f)(String(k ?? ''));
      }}
      error={errors[f]}
    />
  );

  return (
    // Not dismissed while a search or create is out: its answer would arrive after the choice was made.
    <ModalOverlay
      isOpen
      onOpenChange={(open) => !open && cancel()}
      isDismissable={!busy}
      isKeyboardDismissDisabled={busy}
      className={dialogStyles.overlay}
    >
      <Modal className={dialogStyles.modal}>
        <Dialog className={dialogStyles.dialog}>
          <Heading slot="title" className={dialogStyles.title}>
            New name
          </Heading>
          <form onSubmit={submit} noValidate aria-label="New name">
            <div className={styles.grid}>
              {field('lastOrBusinessName', { isRequired: true })}
              {field('firstName')}
              {field('middleName')}
              {field('dateOfBirth', { type: 'date' })}
              {select('sexId', sexes.data)}
              {select('raceId', races.data)}
            </div>
            {listed.length > 0 && (
              <p className={styles.muted}>
                Also saved from the card:{' '}
                {[
                  ...listed.map((f) => `${f.label} ${f.value}`),
                  ...(card?.addAddress && scan?.address?.oneLine ? [`Address ${scan.address.oneLine}`] : []),
                ].join(', ')}
                . Change these on the name&rsquo;s own page.
              </p>
            )}
            <p className={styles.muted}>
              The name index is searched first. The rest of the name record is completed on the Names screens.
            </p>
            {matches && matches.length > 0 && !duplicate && (
              <div ref={matchesRef} tabIndex={-1} role="group" aria-labelledby={matchesTitleId}>
                <StatusMessage
                  kind="warning"
                  title={<span id={matchesTitleId}>These people are already in the name index</span>}
                >
                  <MatchList>
                    {matches.map((m) => (
                      <MatchCard
                        key={m.nameId}
                        candidate={m}
                        actions={
                          <Button
                            isDisabled={busy || settling}
                            onPress={() => finish({ id: m.nameId, label: nameLabel(m), dateOfBirth: m.dateOfBirth })}
                          >
                            Choose {nameLabel(m)}
                          </Button>
                        }
                      />
                    ))}
                  </MatchList>
                </StatusMessage>
              </div>
            )}
            {duplicate && (
              <DuplicateReviewPanel
                problem={duplicate}
                mode="create"
                isSending={busy || settling}
                onOpen={(nameId) => {
                  if (busyNow.current) return;
                  const m = duplicate.matches.find((x) => x.candidate.nameId === nameId)?.candidate;
                  finish({ id: nameId, label: m ? nameLabel(m) : 'The chosen name', dateOfBirth: m?.dateOfBirth });
                }}
                onConfirm={(review) => void run(() => create(review))}
              />
            )}
            {problem !== undefined && problem !== null && (
              <ProblemMessage error={problem} action="Could not create the name" />
            )}
            {unreadable !== undefined && (
              <StatusMessage
                kind="warning"
                title={unreadable > 0 ? `Name ${unreadable} was created` : 'The name was created'}
              >
                It could not be read back, so it is not the arrestee yet. Search for it in the arrestee search.
              </StatusMessage>
            )}
            <div className={dialogStyles.actions}>
              <Button isDisabled={busy} onPress={cancel}>
                {unreadable !== undefined ? 'Close' : 'Cancel'}
              </Button>
              {/* Not disabled while busy: the focus stays on it (the submit ignores a second press meanwhile). It
                  waits with the list's buttons once the matches are shown, as the focus has moved to the list. */}
              {!duplicate && (
                <Button type="submit" variant="primary" isDisabled={unreadable !== undefined || settling}>
                  {matches && matches.length > 0 ? 'None of these: create the name' : 'Find or create the name'}
                </Button>
              )}
            </div>
          </form>
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}
