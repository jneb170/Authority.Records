// Chooses a business in the name index, by name (POST /names/search, so a name never travels in a URL, #342): the
// employer an employment entry links (classic retirement B8a; the Blazor panel's NameSearchModal, which refused a
// person). Text shaped like a number is never sent.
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
}

export function BusinessPicker({
  id,
  label,
  onChoose,
  excludeId,
}: {
  id: string;
  label: string;
  onChoose: (business: ChosenBusiness) => void;
  /** The name being edited: it cannot be its own employer. */
  excludeId: string;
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
      description={
        held
          ? 'Search by name. A number is never searched here.'
          : tooMany
            ? tooManyNameWordsText
            : 'A business in the name index, by the start of its name.'
      }
      inputValue={text}
      onInputChange={setText}
      items={items}
      getKey={(n) => n.id}
      textValue={(n) => n.lastOrBusinessName}
      renderItem={(n) => (
        <span>
          <strong>{n.lastOrBusinessName}</strong> · No. {n.recordNumber}
        </span>
      )}
      onChoose={(n) => {
        onChoose({ id: n.id, name: n.lastOrBusinessName, recordNumber: n.recordNumber });
        setText('');
      }}
      isLoading={search.isFetching || term !== text.trim()}
      emptyText="No business matches."
      minLength={held || tooMany ? Number.POSITIVE_INFINITY : 2}
    />
  );
}
