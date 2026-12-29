// Chooses a business in the name index, by name (POST /names/search, so a name never travels in a URL, #342): the
// employer an employment entry links (classic retirement B8a; the Blazor panel's NameSearchModal, which refused a
// person), and the organization a NIBRS victim links, or its link is moved to (roadmap 1.13, D17). Text shaped like a
// number is never sent.
import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { api, unwrap } from '../../../api/client';
import type { components } from '../../../api/schema.gen';
import { SearchComboBox } from '../../../components/SearchComboBox';
import { useDebounced } from '../../../components/useDebounced';
import { looksLikeIdentifier, tooManyNameWords, tooManyNameWordsText } from '../nameDisplay';

type NameResult = components['schemas']['NameDto'];

export interface ChosenBusiness {
  id: string;
  name: string;
  recordNumber: number;
  /** The organization's type (roadmap 1.13, D2), or null when it is not recorded. */
  organizationType: string | null;
}

export function BusinessPicker({
  id,
  label,
  onChoose,
  excludeId,
  noun = 'business',
  onActivity,
  fieldError,
}: {
  id: string;
  label: string;
  onChoose: (business: ChosenBusiness) => void;
  /** The name being edited: it cannot be its own employer. */
  excludeId?: string;
  /** What the picker chooses, in its hint and its "none" text: a business, or an organization. */
  noun?: string;
  /** Typing in it, for a screen that keeps a lock alive while its user types. */
  onActivity?: (() => void) | undefined;
  /** A validation error for the choice, shown on the search. */
  fieldError?: string | undefined;
}) {
  const [text, setText] = useState('');
  const held = looksLikeIdentifier(text);
  const tooMany = !held && tooManyNameWords(text);
  const term = useDebounced(held || tooMany ? '' : text.trim());
  const search = useQuery({
    queryKey: ['names', 'search', term, 'Business'],
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.POST('/api/v1/names/search', {
          signal,
          body: { nameContains: term, nameType: 'Business', sort: 'lastname', descending: false, pageSize: 10 },
        }),
      ),
    enabled: term.length >= 2,
    staleTime: 30_000,
  });
  const items: NameResult[] =
    text.trim() && !held && !tooMany && term === text.trim()
      ? (search.data?.items ?? []).filter((n) => n.id !== excludeId)
      : [];
  return (
    <SearchComboBox<NameResult>
      id={id}
      label={label}
      error={fieldError}
      description={
        held ? 'Search by name. A number is never searched here.' : tooMany ? tooManyNameWordsText : undefined
      }
      placeholder={`The start of the ${noun}'s name`}
      autoCapitalize="words"
      inputValue={text}
      onInputChange={(value) => {
        setText(value);
        onActivity?.();
      }}
      items={items}
      getKey={(n) => n.id}
      textValue={(n) => n.lastOrBusinessName}
      renderItem={(n) => (
        <span>
          <strong>{n.lastOrBusinessName}</strong> · No. {n.recordNumber}
        </span>
      )}
      onChoose={(n) => {
        onChoose({
          id: n.id,
          name: n.lastOrBusinessName,
          recordNumber: n.recordNumber,
          organizationType: n.organizationType ?? null,
        });
        setText('');
      }}
      isLoading={search.isFetching || term !== text.trim()}
      emptyText={`No ${noun} matches.`}
      minLength={held || tooMany ? Number.POSITIVE_INFINITY : 2}
    />
  );
}
