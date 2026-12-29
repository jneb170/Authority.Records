// Finds the item to put on a report: by part of its serial or owner-applied number, or by make or description. A
// number is searched with a POST (POST /property/serial-search) and kept in this component's state, never in a URL,
// a query key or browser storage. The make and description searches are the list's filters (GET /property), whose
// text goes into the query string and the query cache, so each has its own debounced term that only ever holds text
// that is safe to send that way: never the number search's text, and never text shaped like a number. Switching the
// search from number to make therefore cannot send a number typed a moment before.
import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ExternalLink } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { ProblemMessage } from '../../components/ProblemMessage';
import { SearchComboBox } from '../../components/SearchComboBox';
import { SelectField } from '../../components/fields';
import { useDebounced } from '../../components/useDebounced';
import { propertyListQuery, searchBySerial, type PropertyListItem } from './api';
import { itemTitle, serialText } from './display';
import { isMatchable, looksLikeNumber } from './propertyForm';
import styles from './property.module.css';

export type ChosenItem = Pick<
  PropertyListItem,
  'id' | 'recordNumber' | 'propertyDescriptionCode' | 'propertyDescriptionLabel' | 'make' | 'model'
>;

const findBy = [
  { id: 'number', label: 'Serial or owner-applied number', noun: 'serial or owner-applied number' },
  { id: 'make', label: 'Make or brand', noun: 'make' },
  { id: 'description', label: 'Description', noun: 'description' },
] as const;
type FindBy = (typeof findBy)[number]['id'];

/** The term the list search (a GET) may send for what is typed now: none in number mode or for number-like text. */
export function listSearchTerm(byNumber: boolean, text: string): string {
  const term = text.trim();
  return byNumber || looksLikeNumber(term) ? '' : term;
}

// The answer of the number search, for the term it answers: its items, or the failure (a refused term has no items).
type NumberAnswer = { for: string; items: PropertyListItem[]; error?: unknown };

export function ItemPicker({
  id,
  onChoose,
  error,
}: {
  id: string;
  onChoose: (item: ChosenItem) => void;
  error?: string;
}) {
  const [by, setBy] = useState<FindBy>('number');
  const [text, setText] = useState('');
  const current = text.trim();
  const byNumber = by === 'number';
  const heldBack = !byNumber && looksLikeNumber(current);
  // Each search has its own settled term, worked out from what is safe for it before the pause, not after.
  const listTerm = useDebounced(listSearchTerm(byNumber, text));
  const numberTerm = useDebounced(byNumber ? current : '');

  const listed = useQuery({
    ...propertyListQuery({
      make: by === 'make' ? listTerm : undefined,
      q: by === 'description' ? listTerm : undefined,
      all: true,
      sort: 'num',
      desc: true,
      page: 1,
      size: 25,
    }),
    enabled: !byNumber && listTerm.length >= 2,
  });

  const [answer, setAnswer] = useState<NumberAnswer>();
  useEffect(() => {
    if (!isMatchable(numberTerm)) return;
    const controller = new AbortController();
    searchBySerial(numberTerm, 1, 25, controller.signal).then(
      (page) => setAnswer({ for: numberTerm, items: page.items }),
      (e: unknown) => {
        if (controller.signal.aborted) return;
        // Recorded for the term, so the list stops waiting; a refused term (400) just finds nothing.
        const refused = e instanceof ApiProblem && e.code === ProblemCodes.validation;
        setAnswer({ for: numberTerm, items: [], error: refused ? undefined : e });
      },
    );
    return () => controller.abort();
  }, [numberTerm]);

  const numberAnswer = byNumber && answer?.for === current ? answer : undefined;
  const items: PropertyListItem[] = byNumber
    ? isMatchable(current)
      ? (numberAnswer?.items ?? [])
      : []
    : !heldBack && listTerm === current && !listed.isPlaceholderData
      ? (listed.data?.items ?? [])
      : [];
  const loading = byNumber
    ? isMatchable(current) && numberAnswer === undefined
    : !heldBack && (listed.isFetching || listTerm !== current);
  // The search finished and found nothing: say which field it searched and offer the others.
  const foundNothing = byNumber
    ? numberAnswer !== undefined && numberAnswer.error === undefined && items.length === 0
    : !heldBack && listTerm === current && listTerm.length >= 2 && !loading && !listed.error && items.length === 0;
  const searched = findBy.find((f) => f.id === by) ?? findBy[0];
  // Text with a digit may be part of a number, which stays out of the list searches (see the top of this file), so it
  // is not carried into them; plain words are, and any text may go to the number search (a POST).
  const switchTo = (to: FindBy) => {
    setText(to !== 'number' && /\d/.test(text) ? '' : text);
    setBy(to);
  };
  return (
    <div className={styles.stack}>
      <div className={styles.fieldGrid}>
        <SelectField
          label="Find the item by"
          options={findBy.map((f) => ({ id: f.id, label: f.label }))}
          selectedKey={by}
          onSelectionChange={(k) => {
            setBy(k as FindBy);
            setText('');
          }}
        />
        <SearchComboBox<PropertyListItem>
          id={id}
          label="Item in the property index"
          autoCapitalize={byNumber ? 'characters' : by === 'make' ? 'words' : undefined}
          isRequired
          description={
            heldBack
              ? 'That looks like a number: find it by serial or owner-applied number instead.'
              : byNumber
                ? 'At least four letters and digits of the number.'
                : 'At least two letters.'
          }
          error={error}
          inputValue={text}
          onInputChange={setText}
          items={items}
          getKey={(p) => p.id}
          textValue={(p) => `No. ${p.recordNumber} ${itemTitle(p)}`}
          renderItem={(p) => (
            <span>
              <strong>{itemTitle(p)}</strong>
              <span className={styles.muted}>
                {' '}
                · No. {p.recordNumber} · serial {serialText(p)}
              </span>
            </span>
          )}
          onChoose={(p) => {
            onChoose(p);
            setText('');
          }}
          isLoading={loading}
          emptyText={`No item with that ${searched.noun}. Try ${findBy
            .filter((f) => f.id !== by)
            .map((f) => f.noun)
            .join(' or ')}.`}
          minLength={heldBack ? Number.POSITIVE_INFINITY : byNumber ? 4 : 2}
        />
      </div>
      {foundNothing && (
        <p className={styles.muted}>
          Searched by {searched.noun}. Search by{' '}
          {findBy
            .filter((f) => f.id !== by)
            .map((f, i) => (
              <span key={f.id}>
                {i > 0 && ' or by '}
                <button
                  type="button"
                  className={styles.linkButton}
                  aria-label={`Search by ${f.noun}`}
                  onClick={() => switchTo(f.id)}
                >
                  {f.noun}
                </button>
              </span>
            ))}{' '}
          instead?
        </p>
      )}
      {numberAnswer?.error !== undefined && (
        <ProblemMessage error={numberAnswer.error} action="Could not search the numbers" />
      )}
      {!byNumber && listed.error && <ProblemMessage error={listed.error} action="Could not search the index" />}
      <p className={styles.muted}>
        Not in the index yet?{' '}
        <a href="/app/property/new" target="_blank" rel="noreferrer">
          Add a new item
          <ExternalLink aria-hidden="true" width="0.9em" height="0.9em" />
          <span className="sr-only"> (opens in a new tab)</span>
        </a>
        , then find it here.
      </p>
    </div>
  );
}
