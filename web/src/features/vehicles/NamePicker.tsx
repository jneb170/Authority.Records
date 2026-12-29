// Chooses a person in the name index, by name (POST /names/search, so a name never travels in a URL, #342): an owner
// linked to the vehicle, or the driver and owner a report recorded. Text shaped like a number (an SSN, a licence) is
// never sent. Needs name.read; the caller says so instead of offering it without.
import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { X } from 'lucide-react';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { Button } from '../../components/Button';
import { SearchComboBox } from '../../components/SearchComboBox';
import { useDebounced } from '../../components/useDebounced';
import { tooManyNameWords, tooManyNameWordsText } from '../names/nameDisplay';
import { personName } from './display';
import { normalizeNumber } from './vin';
import { StandIn } from '../../components/Value';
import styles from './vehicles.module.css';

type NameResult = components['schemas']['NameDto'];

/** A person chosen: the name's id, and how it reads. */
export interface ChosenName {
  id: string;
  label: string;
  recordNumber?: number | undefined;
}

/** Whether text typed into the name search looks like a number (an SSN, a licence): it is not sent. */
export function looksLikeNumber(text: string): boolean {
  if (/\d{3}[- ]?\d{2}[- ]?\d{4}/.test(text)) return true;
  return text.split(/\s+/).some((token) => {
    const n = normalizeNumber(token) ?? '';
    return n.length >= 6 && (n.match(/\d/g)?.length ?? 0) >= 3;
  });
}

/** A name by its id, for a person a record names (the driver a report recorded). */
export const nameByIdQuery = (id: string) => ({
  queryKey: ['names', 'detail', id] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) =>
    unwrap(() => api.GET('/api/v1/names/{id}', { signal, params: { path: { id } } })),
  staleTime: 60_000,
});

/** A person a record names, as a link to the name, once read. */
export function NameLink({ id }: { id: string }) {
  const { data, error } = useQuery(nameByIdQuery(id));
  if (error) return <StandIn>A person is recorded but could not be read.</StandIn>;
  if (!data) return <StandIn>…</StandIn>;
  return (
    <Link to="/names/$nameId" params={{ nameId: id }}>
      {personName(data)}
    </Link>
  );
}

export function NamePicker({
  id,
  label,
  value,
  onChange,
  isRequired,
  error,
  removeLabel,
}: {
  id: string;
  label: string;
  /** The person chosen, or undefined for none. */
  value: ChosenName | undefined;
  onChange: (name: ChosenName | undefined) => void;
  isRequired?: boolean;
  error?: string | undefined;
  /** The button that takes the chosen person off ("Remove the driver"). */
  removeLabel: string;
}) {
  const [text, setText] = useState('');
  const held = looksLikeNumber(text);
  // More words than the server reads is refused there: kept back here, and the hint says why.
  const tooMany = !held && tooManyNameWords(text);
  const term = useDebounced(held || tooMany ? '' : text.trim());
  const search = useQuery({
    // People and businesses: not the arrest search's key, which asks for people only.
    queryKey: ['names', 'search', term, 'any'],
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/names/search', {
          signal,
          body: { nameContains: term, sort: 'lastname', descending: false, pageSize: 10 },
        }),
      ),
    enabled: term.length >= 2,
    staleTime: 30_000,
  });
  const items: NameResult[] =
    text.trim() && !held && !tooMany && term === text.trim() ? (search.data?.items ?? []) : [];
  return (
    <div className={styles.stack}>
      {value && (
        <p className={styles.chosen}>
          <span>
            {label}: <strong>{value.label}</strong>
            {value.recordNumber !== undefined && <span className={styles.muted}> · No. {value.recordNumber}</span>}
          </span>
          <Button variant="quiet" onPress={() => onChange(undefined)}>
            <X aria-hidden="true" />
            {removeLabel}
          </Button>
        </p>
      )}
      <SearchComboBox<NameResult>
        id={id}
        label={value ? `Change the ${label.toLowerCase()}` : label}
        isRequired={isRequired && !value}
        description={
          held ? 'Search by name. A number is never searched here.' : tooMany ? tooManyNameWordsText : undefined
        }
        placeholder="Doe, Doe, J or a business name"
        autoCapitalize="words"
        error={error}
        inputValue={text}
        onInputChange={setText}
        items={items}
        getKey={(n) => n.id}
        textValue={(n) => personName(n)}
        renderItem={(n) => (
          <span>
            <strong>{personName(n)}</strong>
            <span className={styles.muted}> · No. {n.recordNumber}</span>
          </span>
        )}
        onChoose={(n) => {
          onChange({ id: n.id, label: personName(n), recordNumber: n.recordNumber });
          setText('');
        }}
        isLoading={search.isFetching || term !== text.trim()}
        emptyText="No names match."
        minLength={held || tooMany ? Number.POSITIVE_INFINITY : 2}
      />
    </div>
  );
}
