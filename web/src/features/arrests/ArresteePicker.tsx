// The arrestee, and in edit mode a search of the name index to choose another (as the classic NameSearchModal: people
// only). Choosing one stages it; the server copies the new person's snapshot when the arrest is saved, so the screen
// never handles that person's SSN. Shown only to a user who may read names (ArrestScreen decides). A name's masked
// SSN and other identifiers are never shown in the results: name, date of birth and record number are enough to
// tell people apart here.
import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Undo2 } from 'lucide-react';
import { Button } from '../../components/Button';
import { ProblemMessage } from '../../components/ProblemMessage';
import { SearchComboBox } from '../../components/SearchComboBox';
import { nameSearchQuery, type NameResult } from './api';
import { identifierNotSearched, looksLikeIdentifier, safeNameTerm } from './searchTerm';
import { tooManyNameWords, tooManyNameWordsText } from '../names/nameDisplay';
import { useAnnouncement } from './useAnnouncement';
import { useDebounced } from '../../components/useDebounced';
import { formatWallDate } from './wallClock';
import styles from './arrests.module.css';
import { focusWhenPresent } from '../../components/focusAfterDialog';

export interface ArresteePickerProps {
  current: { id: string | null | undefined; label: string | null | undefined; recordNumber: number | null | undefined };
  staged: { id: string; label: string } | undefined;
  editing: boolean;
  /** Whether the choice is staged, is the current arrestee already, or waits for the user's word (a dialog). */
  onChoose: (name: { id: string; label: string }) => 'staged' | 'same' | 'asking';
  onUndo: () => void;
  /** Typing in the search is the user's input: it renews the lock. */
  onActivity?: () => void;
}

/** "Doe, John Q" for a person; the business name for a business. */
export function nameLabel(n: Pick<NameResult, 'lastOrBusinessName' | 'firstName' | 'middleName'>): string {
  const given = [n.firstName, n.middleName].filter(Boolean).join(' ');
  return given ? `${n.lastOrBusinessName}, ${given}` : n.lastOrBusinessName;
}

/** The arrestee search's id: the completeness checklist (ArrestReadiness) moves the focus here. */
export const arresteeSearchId = 'arrest-arrestee-search';
const searchId = arresteeSearchId;

export function ArresteePicker({ current, staged, editing, onChoose, onUndo, onActivity }: ArresteePickerProps) {
  const [announcement, say] = useAnnouncement();
  const currentLabel = current.label ?? 'No name linked';
  return (
    <div className={styles.arrestee}>
      <p className={styles.linkRow}>
        {staged ? (
          <>
            <span>
              <del>{currentLabel}</del> → <strong>{staged.label}</strong>
              <span className={styles.tag}>
                Replaces the arrestee on save; their details are copied from the name record
              </span>
            </span>
            {/* Staging is for the editor: once the lock lapses or is lost the staged change stays shown, read only. */}
            {editing && (
              <Button
                variant="quiet"
                onPress={() => {
                  onUndo();
                  say(current.id ? `${currentLabel} stays the arrestee.` : 'No arrestee will be linked.');
                  // The button goes with the staged change: focus moves to the search, which stays.
                  focusWhenPresent(() => document.getElementById(searchId));
                }}
              >
                <Undo2 aria-hidden="true" />
                Undo the change of arrestee
              </Button>
            )}
          </>
        ) : current.id ? (
          <Link to="/names/$nameId" params={{ nameId: current.id }}>
            {current.label ?? `Name #${current.recordNumber ?? ''}`}
          </Link>
        ) : (
          <span>None linked</span>
        )}
      </p>
      {editing && (
        <NameSearch
          onActivity={onActivity}
          onChoose={(n) => {
            const outcome = onChoose(n);
            // Choosing the current arrestee changes nothing (and drops a staged change): said, as the incidents say
            // "already linked". A choice that asks first is said by its dialog.
            if (outcome === 'same') say(`${n.label} is already the arrestee.`);
            else if (outcome === 'staged') say(`${n.label} will be the arrestee on save.`);
          }}
        />
      )}
      <p role="status" className="sr-only">
        {announcement}
      </p>
    </div>
  );
}

/** The name index search, people only (also the new-arrest screen's arrestee search). */
export function NameSearch({
  onChoose,
  onActivity,
  label = 'Change the arrestee',
  id = searchId,
  fieldError,
  onTyped,
}: {
  /** The name chosen, with its record number (a citation's officer keeps it with the name record) and date of birth. */
  onChoose: (name: {
    id: string;
    label: string;
    recordNumber: number;
    dateOfBirth?: string | null | undefined;
  }) => void;
  onActivity?: (() => void) | undefined;
  label?: string;
  id?: string;
  /** A validation error for the arrestee, shown on the search. */
  fieldError?: string | undefined;
  /** What is typed, when it is a name term (never an identifier): the new-name dialog starts from it. */
  onTyped?: ((term: string) => void) | undefined;
}) {
  const [text, setText] = useState('');
  const blocked = looksLikeIdentifier(text);
  // More words than the server reads is refused there: kept back here, and the hint says why.
  const tooMany = !blocked && tooManyNameWords(text);
  const wanted = tooMany ? '' : (safeNameTerm(text)?.trim() ?? '');
  const term = useDebounced(wanted);
  const { data, isFetching, error } = useQuery(nameSearchQuery(term));
  // No results once the box is cleared (after a choice): the last search's results would reopen the list.
  const items: NameResult[] = text.trim() && !blocked && !tooMany ? (data?.items ?? []) : [];
  return (
    <>
      <SearchComboBox<NameResult>
        id={id}
        label={label}
        error={fieldError}
        // The name index search matches a name as the search box does (NameContains, roadmap 1.14 A8): the start of
        // each word, or "Doe, John"; the hint and the empty text say what it takes, never to add the person.
        description={blocked ? identifierNotSearched : tooMany ? tooManyNameWordsText : undefined}
        placeholder="Doe or Doe, J"
        inputValue={text}
        onInputChange={(value) => {
          setText(value);
          onActivity?.();
          onTyped?.(safeNameTerm(value) ?? '');
        }}
        items={items}
        getKey={(n) => n.id}
        textValue={(n) => nameLabel(n)}
        renderItem={(n) => (
          <span>
            <strong>{nameLabel(n)}</strong>
            <span className={styles.rowMeta}>
              {n.dateOfBirth ? ` · born ${formatWallDate(n.dateOfBirth)}` : ''} · #{n.recordNumber}
            </span>
          </span>
        )}
        onChoose={(n) => {
          onChoose({ id: n.id, label: nameLabel(n), recordNumber: n.recordNumber, dateOfBirth: n.dateOfBirth });
          setText('');
        }}
        // Still loading while the typed text waits out the pause, so "none" is never said before the search ran.
        isLoading={isFetching || term !== wanted}
        emptyText={'No names match. Search a name or the start of one, such as "Doe" or "Doe, J".'}
        // A held-back term was never searched: the list stays closed rather than say nothing matched.
        minLength={blocked || tooMany ? Number.POSITIVE_INFINITY : 2}
      />
      {error && <ProblemMessage error={error} action="Could not search names" />}
    </>
  );
}
