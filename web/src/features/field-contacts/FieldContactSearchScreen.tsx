// Find a field contact by who, what or where it was about (roadmap 1.17 PR 8b, D21 and D22; POST /field-contacts/search, PR 4c).
// Everything typed has to fit. What the reader has no permission to look up by is not asked: a person needs names, a place needs
// locations, a plate neither. A row names one person, the one who fits (D9). What is typed is never in the address, and each
// search is sent once, when it is asked for (contactSearch.ts), since each is written to the audit log.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { Search, X } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { ApiProblem } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { TextField } from '../../components/fields';
import { serverFieldKey } from '../../components/form';
import { typedSearchState } from '../../components/typedSearch';
import { useFocusFirstInvalid } from '../../components/useFocusFirstInvalid';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { placeServerErrors, without, type Errors } from '../evidence/formErrors';
import { fieldContactKeys, fieldContactOptionsQuery } from './api';
import { contactColumns, pickColumns } from './contactColumns';
import { ContactPages } from './ContactPages';
import {
  asksForSomething,
  contactSearchQuery,
  readContactTyped,
  runContactSearch,
  searchLimits,
  typedContactSearch,
  type ContactCriteria,
  type ContactSearchParams,
} from './contactSearch';
import styles from './field-contacts.module.css';

/** The server's name of each field, in lower case (serverFieldKey). */
const serverFields: Record<string, keyof ContactCriteria> = {
  name: 'name',
  dateofbirth: 'dateOfBirth',
  platepattern: 'plate',
  platestatecode: 'plateState',
  addresscontains: 'address',
  from: 'from',
  to: 'to',
  purpose: 'purpose',
};

export function FieldContactSearchScreen({ params }: { params: ContactSearchParams }) {
  const navigate = useNavigate({ from: '/field-contacts/search' });
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  const { data: settings } = useAgencySettings();
  const { data: options, error: optionsError } = useQuery(fieldContactOptionsQuery());
  const { data, error, isFetching, isPlaceholderData } = useQuery(contactSearchQuery(params));
  // Another page's rows stand in only while this one is on its way: Back to a page no longer in memory sends nothing.
  const page = isPlaceholderData && !isFetching ? undefined : data;
  const { criteria } = params;
  const searched = asksForSomething(criteria);

  useEffect(() => {
    document.title = 'Find a field contact — Authority Records';
  }, []);

  // The form is remounted only when the search changes from outside it (Back, Forward), so its own Search keeps the focus.
  const criteriaJson = JSON.stringify(criteria);
  const applied = useRef<string | null>(null);
  const [formKey, setFormKey] = useState(0);
  const seen = useRef(criteriaJson);
  useEffect(() => {
    if (criteriaJson === seen.current) return;
    seen.current = criteriaJson;
    if (criteriaJson !== applied.current) setFormKey((k) => k + 1);
    applied.current = null;
  }, [criteriaJson]);

  /** Sends it, and says whether it was answered; what goes wrong is in the query, which the screen shows. */
  const search = async (next: ContactSearchParams) => {
    void navigate({
      search: { page: next.page === 1 ? undefined : next.page, size: next.size === 50 ? undefined : next.size },
      state: typedSearchState(typedContactSearch, next.criteria),
    });
    return runContactSearch(queryClient, next).then(
      () => true,
      () => false,
    );
  };

  const asksPurpose = options?.searchPurposeRequired ?? false;
  const placed = placeServerErrors(error, (key) => {
    const field = serverFields[key];
    // Not on the form, so said beside it.
    return field === 'purpose' && !asksPurpose ? undefined : field;
  });
  // The agency asks for a purpose since the options were read: they are read again, and the form then asks.
  const purposeMissing =
    !asksPurpose &&
    error instanceof ApiProblem &&
    Object.keys(error.problem.errors ?? {}).some((key) => serverFields[serverFieldKey(key)] === 'purpose');
  useEffect(() => {
    if (purposeMissing) void queryClient.invalidateQueries({ queryKey: fieldContactKeys.options });
  }, [purposeMissing, queryClient]);
  const when = (at: string) =>
    settings ? formatInstant(utcInstant(at), settings.timeZoneId, settings.timeDisplayFormat) : '…';

  return (
    <>
      <PageHeader
        eyebrow="Field contacts"
        title="Find a field contact"
        meta="By who, what or where it was about. Everything you enter has to fit."
      />
      <ContactPages />
      {optionsError && !options && (
        <ProblemMessage error={optionsError} action="Could not load what the search needs to ask" />
      )}
      <SearchForm
        key={formKey}
        criteria={criteria}
        mayName={hasPermission(user, Permissions.nameRead)}
        mayPlace={hasPermission(user, Permissions.locationRead)}
        asksPurpose={asksPurpose}
        // Whether a purpose is asked for is not guessed: the search waits for it.
        isReady={options !== undefined}
        refused={placed?.errors}
        refusal={error}
        onSearch={async (next) => {
          // As the address's state is read back: its fields in their own order, not in the order they were typed.
          applied.current = JSON.stringify(readContactTyped(next));
          return search({ criteria: next, page: 1, size: params.size });
        }}
        onClear={() => {
          applied.current = '{}';
          void navigate({ search: {}, state: typedSearchState(typedContactSearch, {}) });
        }}
      />
      {placed && placed.other.length > 0 && (
        <StatusMessage kind="error" title="Could not search">
          {placed.other.join(' ')}
        </StatusMessage>
      )}
      {error && !placed ? (
        <ProblemMessage error={error} action="Could not search the field contacts" />
      ) : isFetching || page ? (
        <div className={styles.listCard}>
          <DataTable
            label="Field contacts found"
            // Who, what, when and where, few enough that a laptop shows them as one line each.
            columns={pickColumns(
              contactColumns(options, when),
              'recordNumber',
              'when',
              'kind',
              'reason',
              'person',
              'place',
              'status',
            )}
            rows={page?.items ?? []}
            rowKey={(c) => c.id}
            rowHref={(c) => `/app/field-contacts/${c.id}`}
            isLoading={isFetching}
            empty="No field contact that you can open fits all of that."
          />
          {page && page.totalCount > 0 && (
            <Pager
              label="Pages of field contacts found"
              page={page.pageNumber}
              pageSize={page.pageSize}
              totalCount={page.totalCount}
              onPageChange={(p) => void search({ ...params, page: p })}
              onPageSizeChange={(size) => void search({ ...params, page: 1, size })}
            />
          )}
        </div>
      ) : (
        searched && !error && <p className={styles.note}>Press Search to see what fits now.</p>
      )}
    </>
  );
}

function SearchForm({
  criteria,
  mayName,
  mayPlace,
  asksPurpose,
  isReady,
  refused,
  refusal,
  onSearch,
  onClear,
}: {
  criteria: ContactCriteria;
  mayName: boolean;
  mayPlace: boolean;
  asksPurpose: boolean;
  isReady: boolean;
  /** What the server said of the search on screen, by field. */
  refused: Errors | undefined;
  /** The refusal itself: a new one each time a search is refused. */
  refusal: unknown;
  /** Sends the search; false when it was refused or not answered. */
  onSearch: (criteria: ContactCriteria) => Promise<boolean>;
  onClear: () => void;
}) {
  const [values, setValues] = useState<Record<string, string>>(() =>
    // One that was not fit to read back is there as undefined.
    Object.fromEntries(Object.entries(criteria).filter(([, v]) => v !== undefined)),
  );
  const [found, setFound] = useState<Errors>({});
  // The server's words stand until that field is changed or another search is sent.
  const [changed, setChanged] = useState<ReadonlySet<string>>(new Set());
  const form = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(form);
  // The names' field is not there for everybody: "nothing to search by" is then said on the plate.
  const first: keyof ContactCriteria = mayName ? 'name' : 'plate';
  const onForm = (name: string) => (name === 'name' ? first : name);
  const errorOf = (name: keyof ContactCriteria) => {
    if (found[name]) return found[name];
    if (changed.has(name)) return undefined;
    return Object.entries(refused ?? {}).find(([field]) => onForm(field) === name)?.[1];
  };
  const field = (name: keyof ContactCriteria) => ({
    value: values[name] ?? '',
    onChange: (value: string) => {
      setValues((v) => ({ ...v, [name]: value }));
      setFound((errors) => without(errors, name));
      setChanged((c) => new Set([...c, name]));
    },
    error: errorOf(name),
  });

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (!isReady) return;
    const next = Object.fromEntries(
      Object.entries(values)
        .map(([k, v]) => [k, v.trim()] as const)
        .filter(([, v]) => v !== ''),
    ) as ContactCriteria;
    const errors: Errors = {};
    if (!asksForSomething(next))
      errors[first] = mayPlace
        ? 'Enter a person, a plate or a place. For the days alone, use the list.'
        : 'Enter a person or a plate. For the days alone, use the list.';
    if (next.plateState && !next.plate) errors.plate = 'Enter the plate with its state.';
    if (next.from && next.to && next.to < next.from) errors.to = 'The last day cannot be before the first.';
    // The browser's date box takes a year of up to six figures; neither the server nor the history entry does.
    const readBack = readContactTyped(next);
    for (const day of ['dateOfBirth', 'from', 'to'] as const)
      if (next[day] && !readBack[day]) errors[day] = 'Enter the year in four figures.';
    if (asksPurpose && !next.purpose) errors.purpose = 'Say what the search is for.';
    setFound(errors);
    if (Object.keys(errors).length === 0) {
      setChanged(new Set());
      sent.current = true;
      if (await onSearch(next)) sent.current = false;
    } else focusFirstInvalid();
  };
  // Its own search refused: the refusal is on the fields a render after the answer came. One found again with Back moves nothing.
  const sent = useRef(false);
  useEffect(() => {
    if (!refusal || !sent.current) return;
    sent.current = false;
    form.current?.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus();
  }, [refusal]);
  const clear = () => {
    setValues({});
    setFound({});
    setChanged(new Set(Object.values(serverFields)));
    onClear();
    form.current?.querySelector<HTMLElement>('input')?.focus();
  };

  return (
    <form
      ref={form}
      role="search"
      aria-label="Find a field contact"
      className={styles.searchForm}
      noValidate
      onSubmit={(e) => void submit(e)}
    >
      {mayName && (
        <>
          <TextField
            label="Person"
            help="As in the Names search: a name or part of one, last name first or not. Aliases are looked in too."
            autoComplete="off"
            maxLength={searchLimits.name}
            {...field('name')}
          />
          <TextField label="Date of birth" type="date" {...field('dateOfBirth')} />
        </>
      )}
      <TextField
        label="Plate"
        help="Use ? for one letter or figure you don’t know, and * for any number of them."
        autoComplete="off"
        spellCheck={false}
        maxLength={searchLimits.plate}
        {...field('plate')}
      />
      <TextField
        label="Plate state"
        help="The two-letter code, such as TX. Blank for any."
        autoComplete="off"
        spellCheck={false}
        maxLength={searchLimits.plateState}
        {...field('plateState')}
      />
      {mayPlace && (
        <TextField
          label="Place"
          help="Words of the address or of the place’s name."
          autoComplete="off"
          maxLength={searchLimits.address}
          {...field('address')}
        />
      )}
      <TextField label="From" type="date" {...field('from')} />
      <TextField label="To" type="date" {...field('to')} />
      {asksPurpose && (
        <TextField
          label="Purpose of the search"
          isRequired
          help="Your agency asks for it. It is kept with the search in the audit log."
          autoComplete="off"
          maxLength={searchLimits.purpose}
          {...field('purpose')}
        />
      )}
      <div className={styles.filterActions}>
        <Button type="submit" variant="primary" isDisabled={!isReady}>
          <Search aria-hidden="true" />
          Search
        </Button>
        {Object.values(values).some(Boolean) && (
          <Button variant="quiet" onPress={clear}>
            <X aria-hidden="true" />
            Clear
          </Button>
        )}
      </div>
    </form>
  );
}
