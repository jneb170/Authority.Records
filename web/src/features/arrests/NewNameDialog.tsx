// A new name from the new-arrest form (Documents/specs/web-arrests.md, "New arrest", item 1): last, first, middle,
// date of birth, sex and race, enough to choose the arrestee and stay in the form. Search before create: the name
// index is searched first (POST /names/matches, so nothing typed travels in a URL), and a match can be chosen instead.
// The create then carries the reviewed matches; the server's own duplicate check (409 name.possible-duplicate or
// name.duplicate-blocked) is shown with the Names screens' review panel. The full name record is completed on the
// Names screens later. The server decides; nothing here creates a name it refuses.
import { useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Dialog, Heading, Modal, ModalOverlay } from 'react-aria-components';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { SelectField, TextField } from '../../components/fields';
import { serverFieldKey } from '../../components/form';
import dialogStyles from '../../components/ConfirmDialog.module.css';
import { createName, findMatches, type CreateNameRequest } from '../../api/names';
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

type Field = 'lastOrBusinessName' | 'firstName' | 'middleName' | 'dateOfBirth' | 'sexId' | 'raceId';

const labels: Record<Field, string> = {
  lastOrBusinessName: 'Last name',
  firstName: 'First name',
  middleName: 'Middle name',
  dateOfBirth: 'Date of birth',
  sexId: 'Sex',
  raceId: 'Race',
};

export interface NewNameDialogProps {
  /** What was typed in the arrestee search, as the last name to start from (never an identifier: searchTerm.ts). */
  typed: string;
  onCancel: () => void;
  /** The person chosen: a match from the index, or the name just created. */
  onChosen: (name: { id: string; label: string }) => void;
}

export function NewNameDialog({ typed, onCancel, onChosen }: NewNameDialogProps) {
  const queryClient = useQueryClient();
  const [values, setValues] = useState<Record<Field, string>>({
    lastOrBusinessName: typed.split(',')[0]?.trim() ?? '',
    firstName: typed.split(',')[1]?.trim() ?? '',
    middleName: '',
    dateOfBirth: '',
    sexId: '',
    raceId: '',
  });
  const set = (f: Field) => (v: string) => setValues((s) => ({ ...s, [f]: v }));
  const [errors, setErrors] = useState<Partial<Record<Field, string>>>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  // The index's answer to the search before create; undefined until it has run.
  const [matches, setMatches] = useState<MatchCandidate[]>();
  // The server's duplicate check, when it stopped the create.
  const [duplicate, setDuplicate] = useState<ReturnType<typeof duplicateProblem>>();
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
  });

  const create = async (review: DuplicateReview | undefined) => {
    const body: CreateNameRequest = {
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
    const name = (created as { name?: { id?: string } & Parameters<typeof nameLabel>[0] } | undefined)?.name;
    if (name?.id) onChosen({ id: name.id, label: nameLabel(name) });
    else setUnreadable((created as { recordNumber?: number } | undefined)?.recordNumber ?? 0);
  };

  const run = async (step: () => Promise<void>) => {
    setBusy(true);
    setProblem(undefined);
    try {
      await step();
    } catch (e) {
      const dup = duplicateProblem(e);
      if (dup) {
        setDuplicate(dup);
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
      setBusy(false);
    }
  };

  const submit = (event: FormEvent<HTMLFormElement>) => {
    // A portal inside the arrest's form in the React tree: keep this submit from reaching that form.
    event.preventDefault();
    event.stopPropagation();
    if (busy || unreadable !== undefined) return;
    if (!values.lastOrBusinessName.trim()) {
      setErrors({ lastOrBusinessName: 'Enter the last name.' });
      return;
    }
    setErrors({});
    void run(async () => {
      if (matches === undefined) {
        const controller = new AbortController();
        const found = await findMatches({ ...person(), maxResults: 5 }, controller.signal);
        const candidates = (found as MatchCandidate[] | undefined) ?? [];
        if (candidates.length > 0) {
          setMatches(candidates);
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
      {...extra}
    />
  );
  const select = (f: 'sexId' | 'raceId', items: { id: string; label: string }[] | undefined) => (
    <SelectField
      id={`new-name-${f}`}
      label={labels[f]}
      options={[{ id: '', label: 'Not set' }, ...(items ?? [])]}
      selectedKey={values[f]}
      onSelectionChange={(k) => set(f)(String(k ?? ''))}
      error={errors[f]}
    />
  );

  return (
    <ModalOverlay isOpen onOpenChange={(open) => !open && onCancel()} isDismissable className={dialogStyles.overlay}>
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
            <p className={styles.muted}>
              The name index is searched first. The rest of the name record is completed on the Names screens.
            </p>
            {matches && matches.length > 0 && !duplicate && (
              <StatusMessage kind="warning" title="These people are already in the name index">
                <MatchList>
                  {matches.map((m) => (
                    <MatchCard
                      key={m.nameId}
                      candidate={m}
                      actions={
                        <Button onPress={() => onChosen({ id: m.nameId, label: nameLabel(m) })}>
                          Choose {nameLabel(m)}
                        </Button>
                      }
                    />
                  ))}
                </MatchList>
              </StatusMessage>
            )}
            {duplicate && (
              <DuplicateReviewPanel
                problem={duplicate}
                mode="create"
                isSending={busy}
                onOpen={(nameId) => {
                  const m = duplicate.matches.find((x) => x.candidate.nameId === nameId)?.candidate;
                  onChosen({ id: nameId, label: m ? nameLabel(m) : 'The chosen name' });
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
              <Button onPress={onCancel}>{unreadable !== undefined ? 'Close' : 'Cancel'}</Button>
              {!duplicate && (
                <Button type="submit" variant="primary" isDisabled={busy || unreadable !== undefined}>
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
