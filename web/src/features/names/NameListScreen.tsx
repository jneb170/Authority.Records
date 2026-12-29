// The name search: search-first (issue #211), with the newest names shown until a search is made. The code filters,
// sort and page live in the URL; what is typed lives in the history entry's state (routes.tsx, listSearch.ts), so it is
// never in an address. The server filters, sorts and pages (POST /api/v1/names/search, as the Blazor NameList). Neither
// ever carries an identifier. The driver's licence search (classic retirement B8b) is its own small form, kept in this
// screen's memory only: never the URL or the history entry, so Back or a reload forgets it
// (Documents/specs/web-names.md).
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, useNavigate, useRouterState } from '@tanstack/react-router';
import { Building2, IdCard, Plus, Search, SlidersHorizontal, X } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { LockBadge } from '../../components/LockBadge';
import { ExportCsvButton } from '../../components/DownloadButtons';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { SelectField, TextField } from '../../components/fields';
import { HeightField } from '../../components/HeightField';
import { heightError, heightInches, heightText } from '../../components/typedHeight';
import { claimFocus } from '../../layout/focusHeading';
import { typedSearchState } from '../../components/typedSearch';
import { typedAsName } from '../../components/keyboardKinds';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { useRecordList } from '../../lists/listSettings';
import {
  nameTypedKeys,
  rememberNameSearch,
  seedLastName,
  typedNameList,
  typedNewName,
  type NameListSearch,
  type NameTypedSearch,
} from './listSearch';
import {
  displayNamesQuery,
  exportNameList,
  nameLicenceQuery,
  nameListQuery,
  NamePicklists,
  NameSort,
  organizationTypeNotRecorded,
  type Name,
  type NameLicenceSearch,
  type NameListParams,
} from './api';
import { useOrganizationTypes } from './organizations/organizationTypes';
import {
  ageOn,
  calendarDate,
  dateOfBirthRange,
  displayName,
  formatDate,
  looksLikeIdentifier,
  todayIn,
  tooManyNameWords,
  tooManyNameWordsText,
} from './nameDisplay';
import { usePicklistOptions } from './picklists';
import { useWarrantMarkers, WarrantMarker } from '../warrants/WarrantMarker';
import './notice';
import styles from './names.module.css';

export function NameListScreen({
  params,
  search,
  typed,
}: {
  /** The URL's and the typed search together. */
  params: NameListParams;
  search: NameListSearch;
  typed: NameTypedSearch;
}) {
  const navigate = useNavigate({ from: '/names' });
  const { hidden } = useRecordList('names');
  const user = useCurrentUser();
  const { data: settings, error: settingsError } = useAgencySettings();
  const today = settings ? todayIn(settings.timeZoneId) : undefined;
  const range = dateOfBirthRange(params, today);
  const usesAge = params.ageMin !== undefined || params.ageMax !== undefined;
  // The driver's licence search, while its results are shown in place of the name search's: in this screen's memory
  // only. Any change of the name search (a search, Back, a link) puts the name search back.
  const [licence, setLicence] = useState<NameLicenceSearch>();
  const paramsJson = JSON.stringify(params);
  const [licenceOver, setLicenceOver] = useState(paramsJson);
  if (licenceOver !== paramsJson) {
    setLicenceOver(paramsJson);
    setLicence(undefined);
  }
  const licenceResults = useQuery({
    ...nameLicenceQuery(
      licence ?? { seq: 0, number: '', stateId: undefined, sort: NameSort.recordNumber, desc: true, page: 1, size: 50 },
    ),
    enabled: licence !== undefined,
  });
  // Each licence search's key: its number never is one.
  const licenceSeq = useRef(0);
  // An age needs the agency's date: wait for it rather than guess the browser's.
  const nameResults = useQuery({
    ...nameListQuery(params, range.from, range.to),
    // An identifier in a bookmarked or pasted address is not searched for, so it never becomes a query key either.
    enabled: !licence && (!usesAge || today !== undefined) && !looksLikeIdentifier(params.q ?? ''),
  });
  const { data: page, error, isFetching } = licence ? licenceResults : nameResults;
  // The search waits for the agency's date; without it the list must not say that nothing matched.
  const waitingForToday = usesAge && today === undefined;
  const canCreate = hasPermission(user, Permissions.nameWrite);
  // Who holds the locks on this page, by name, where the user may read display names (records.read).
  const holderIds = hasPermission(user, Permissions.recordsRead)
    ? [
        ...new Set(
          (page?.items ?? [])
            .filter((n) => n.isLocked && n.lockedByUserId && n.lockedByUserId !== user.userId)
            .map((n) => n.lockedByUserId as string),
        ),
      ].sort()
    : [];
  const { data: holderNames } = useQuery(displayNamesQuery(holderIds));
  // The warrant marker (roadmap 1.16, D29): one batch over the page's names, only for a reader of warrants and names.
  const warrants = useWarrantMarkers((page?.items ?? []).map((n) => n.id));
  // A history entry kept by an older version may still carry an identifier: it is not searched, and the screen says so
  // rather than showing an earlier page or "no match" for a search that never ran.
  const identifierKept = looksLikeIdentifier(params.q ?? '');

  const filtersJson = JSON.stringify(filterValues(params));
  const applied = useRef<string | null>(null);
  // A counter, not the URL's key: Back to the URL the form started on must remount it too.
  const [formKey, setFormKey] = useState(0);
  const seen = useRef(filtersJson);
  useEffect(() => {
    if (filtersJson === seen.current) return;
    seen.current = filtersJson;
    if (filtersJson !== applied.current) setFormKey((k) => k + 1);
    applied.current = null;
  }, [filtersJson]);
  // From the profile: the name just deleted (notice.ts).
  // Shown once: the history entry's state is cleared, so Back or a reload does not say it again.
  const deletedInState = useRouterState({ select: (s) => s.location.state.nameDeleted });
  const [deleted, setDeleted] = useState(deletedInState);
  // It takes focus once shown (after the heading has), so a screen reader reads it rather than passing it by.
  const deletedRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (deletedInState !== undefined)
      void navigate({
        search: (prev: NameListSearch) => prev,
        // The notice's state goes; the typed search stays.
        state: (prev) => ({ typedSearch: prev.typedSearch }),
        replace: true,
      }).then(() => claimFocus(deletedRef.current));
  }, [deletedInState, navigate]);
  const searched = licence !== undefined || hasFilters(params);

  // The "Organizations" entry opens this list for organizations (roadmap 1.13 PR 5a): it says so.
  const organizations = params.type === 'Business';
  const unclassified = organizations && params.org === organizationTypeNotRecorded;
  const { labelOf: typeLabel } = useOrganizationTypes();
  useEffect(() => {
    document.title = `${organizations ? 'Organizations' : 'Names'} — Authority Records`;
  }, [organizations]);

  // The profile's breadcrumb comes back to this search (listSearch.ts).
  useEffect(() => rememberNameSearch(user.userId, { search, typed }), [user.userId, search, typed]);

  /** A change of the search: the typed fields into the history entry's state, the rest into the URL. */
  const update = (change: Partial<NameListParams>) => {
    const isTyped = ([k]: [string, unknown]) => (nameTypedKeys as string[]).includes(k);
    const typedChange = Object.fromEntries(Object.entries(change).filter(isTyped)) as NameTypedSearch;
    const inAddress = Object.fromEntries(Object.entries(change).filter((e) => !isTyped(e))) as Partial<NameListParams>;
    void navigate({
      search: (prev: NameListSearch) => ({ ...prev, ...inAddress }),
      // A change with no typed field (a sort, a page) keeps the typed search as it is.
      state: typedSearchState(
        typedNameList,
        Object.keys(typedChange).length > 0 ? { ...typed, ...typedChange } : undefined,
      ),
    });
  };

  // A new name starts from what was searched for, so it is not typed twice (never an identifier: there is none here):
  // the codes in its URL, the typed last name and date of birth in its history entry's state.
  const seed = { type: params.type, sex: params.sex, race: params.race };
  const seedTyped = typedSearchState(typedNewName, {
    last: params.q && !looksLikeIdentifier(params.q) ? seedLastName(params.q, params.type) : undefined,
    dob: params.dobFrom && params.dobFrom === params.dobTo ? params.dobFrom : undefined,
  });
  const bindings = useShortcuts({
    new: canCreate ? () => void navigate({ to: '/names/new', search: seed, state: seedTyped }) : undefined,
  });

  const columns: DataColumn<Name>[] = [
    {
      id: 'photo',
      header: 'Photo',
      width: 4.25,
      phone: 'hidden',
      cell: (n) =>
        n.primaryMugshotUrl ? (
          <img className={styles.thumb} src={n.primaryMugshotUrl} alt={displayName(n)} />
        ) : (
          <span className={styles.muted}>None</span>
        ),
    },
    {
      id: 'name',
      header: organizations ? 'Organization name' : 'Last or business name',
      width: 11.75,
      sortKey: NameSort.lastName,
      isRowHeader: true,
      phone: 'title',
      cell: (n) => (
        <>
          <span className={styles.name}>{n.lastOrBusinessName}</span>{' '}
          <WarrantMarker marker={warrants.markers.get(n.id)} />
        </>
      ),
    },
    { id: 'first', header: 'First', width: 6, sortKey: NameSort.firstName, cell: (n) => n.firstName || '—' },
    { id: 'middle', header: 'Middle', width: 5.5, cell: (n) => n.middleName || '—' },
    {
      id: 'type',
      header: 'Type',
      width: 8.5,
      sortKey: NameSort.type,
      phone: 'badge',
      cell: (n) => <span className={styles.typeBadge}>{n.nameType === 'Business' ? 'Organization' : 'Person'}</span>,
    },
    // An organization's own type and whether it closed (roadmap 1.13, D2, D5), "type not recorded" until a person
    // classifies it (D20).
    {
      id: 'orgType',
      header: 'Organization type',
      cell: (n) =>
        n.nameType !== 'Business' ? (
          '—'
        ) : (
          <span className={styles.orgType}>
            <span>{n.organizationType ? typeLabel(n.organizationType) : 'Type not recorded'}</span>
            {n.closedOn && <span className={styles.muted}>Closed on {formatDate(calendarDate(n.closedOn))}</span>}
          </span>
        ),
    },
    // D20: what its name suggests, never written until a person saves it (the classify screen).
    {
      id: 'suggested',
      header: 'Suggested type',
      cell: (n) =>
        n.suggestedOrganizationType ? (
          typeLabel(n.suggestedOrganizationType)
        ) : (
          <span className={styles.muted}>No suggestion</span>
        ),
    },
    {
      id: 'dob',
      header: 'Date of birth',
      width: 8.5,
      sortKey: NameSort.dateOfBirth,
      cell: (n) => <span className={styles.nowrap}>{formatDate(calendarDate(n.dateOfBirth)) ?? '—'}</span>,
    },
    {
      id: 'age',
      header: 'Age',
      width: 4,
      sortKey: NameSort.age,
      align: 'end',
      cell: (n) => (today ? (ageOn(calendarDate(n.dateOfBirth), today) ?? '—') : '…'),
    },
    {
      id: 'recordNumber',
      header: 'Record #',
      width: 6,
      sortKey: NameSort.recordNumber,
      cell: (n) => <span className={styles.recordNumber}>{n.recordNumber}</span>,
    },
    {
      id: 'lock',
      header: 'Lock',
      width: 5.5,
      cell: (n) =>
        n.isLocked ? (
          <LockBadge
            isYou={n.lockedByUserId === user.userId}
            holder={n.lockedByUserId ? holderNames?.[n.lockedByUserId] : undefined}
          />
        ) : (
          <span className={styles.muted}>Not locked</span>
        ),
    },
  ];

  // A list of organizations has no person's columns; the suggestion shows only beside the unclassified ones.
  const personOnly = new Set(['photo', 'first', 'middle', 'dob', 'age']);
  const shown = columns.filter(
    (c) =>
      (c.id !== 'suggested' || unclassified) &&
      // The type column only on the list of organizations: on the list of everyone it would widen the table past the
      // desktop's room, and each row already says Person or Organization.
      (c.id !== 'orgType' || organizations) &&
      (!organizations || !personOnly.has(c.id)),
  );
  const filterCount = countFilters(params);

  return (
    <>
      <PageHeader
        eyebrow="Master name index"
        title={organizations ? 'Organizations' : 'Names'}
        meta={
          organizations
            ? 'Find an organization before you enter one: a business, school, bank, church, government office or agency.'
            : 'Find a person or organization before you enter one.'
        }
        actions={
          <>
            {/* Only a search the list runs: an identifier is never sent (the server logs an export's filters), and an
                age waits for the agency's date, as the list does. */}
            {!licence && !identifierKept && (!usesAge || today !== undefined) && (
              <ExportCsvButton
                user={user}
                readPermission={Permissions.nameRead}
                exportList={exportNameList(params, range.from, range.to)}
                fallbackName="names.csv"
              />
            )}
            {organizations && canCreate && (
              <Link className={styles.secondaryLink} to="/names/classify">
                <Building2 aria-hidden="true" />
                Classify organizations
              </Link>
            )}
            {canCreate && (
              <Link className={styles.primaryLink} to="/names/new" search={seed} state={seedTyped}>
                <Plus aria-hidden="true" />
                New name
                {bindings && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
              </Link>
            )}
          </>
        }
      />
      <div ref={deletedRef} tabIndex={-1}>
        {deleted !== undefined && (
          <StatusMessage kind="success" dismissible onDismiss={() => setDeleted(undefined)}>
            Name No. {deleted} deleted.
          </StatusMessage>
        )}
      </div>
      {settingsError !== undefined && settingsError !== null && (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      )}
      {/* Remounted only when the search changes from outside the form (Back, Forward, a link), so it shows the filters
          of the search they restore; the form's own Search keeps it, its focus and its open Refine. */}
      <SearchForm
        key={formKey}
        params={params}
        onApply={(f) => {
          applied.current = JSON.stringify(filterValues({ ...params, ...f }));
          // The same search again leaves the address as it is: the licence results still give way to it.
          setLicence(undefined);
          update({ ...f, page: 1 });
        }}
      />
      <LicenceSearchForm
        active={licence !== undefined}
        onSearch={(number, stateId) =>
          setLicence({
            seq: ++licenceSeq.current,
            number,
            stateId,
            sort: NameSort.recordNumber,
            desc: true,
            page: 1,
            size: licence?.size ?? params.size,
          })
        }
        onClear={() => setLicence(undefined)}
      />
      {identifierKept && !licence ? (
        <StatusMessage kind="warning" title="Not searched">
          The search holds what looks like an SSN or a license number, not a name. To find someone by driver’s license,
          use “Search by driver’s license”.
        </StatusMessage>
      ) : error ? (
        <ProblemMessage error={error} action="Could not search the names" />
      ) : (
        <section className={styles.listCard} aria-labelledby="names-results">
          <div className={styles.summary}>
            <h2 id="names-results" className={styles.summaryTitle}>
              {licence ? 'Driver’s license results' : searched ? 'Results' : 'Recently added'}
            </h2>
            {page && (
              <p className={styles.muted} role="status">
                {page.totalCount.toLocaleString()} {page.totalCount === 1 ? 'name' : 'names'}
                {licence
                  ? ' · searched by driver’s license only'
                  : filterCount > 0 && ` · ${filterCount} ${filterCount === 1 ? 'filter' : 'filters'} applied`}
              </p>
            )}
          </div>
          {warrants.checking && page && page.items.length > 0 && (
            <p className={styles.muted}>Checking these names for warrants…</p>
          )}
          {warrants.error !== null && warrants.error !== undefined && (
            // Never taken for none: without the markers a row says nothing about warrants either way.
            <StatusMessage kind="warning" title="Warrants not checked">
              These names could not be checked for warrants. Open a name to see its warrants.
            </StatusMessage>
          )}
          <DataTable
            label={searched ? 'Names found' : 'Recently added names'}
            columns={shown}
            hidden={hidden}
            rows={page?.items ?? []}
            rowKey={(n) => n.id}
            rowHref={(n) => `/app/names/${n.id}`}
            sort={
              licence ? { key: licence.sort, descending: licence.desc } : { key: params.sort, descending: params.desc }
            }
            onSortChange={(s) =>
              licence
                ? setLicence({ ...licence, sort: s.key, desc: s.descending, page: 1 })
                : update({ sort: s.key, desc: s.descending, page: 1 })
            }
            isLoading={isFetching || (!licence && waitingForToday && !settingsError)}
            empty={
              licence
                ? licence.stateId
                  ? 'No name has that driver’s license in that state.'
                  : 'No name has that driver’s license.'
                : waitingForToday
                  ? 'A search by age needs your agency’s settings, which could not be loaded.'
                  : searched
                    ? 'No names match your search.'
                    : 'No names yet.'
            }
          />
          {page && (
            <Pager
              label="Name pages"
              page={page.pageNumber}
              pageSize={page.pageSize}
              totalCount={page.totalCount}
              onPageChange={(p) => (licence ? setLicence({ ...licence, page: p }) : update({ page: p }))}
              onPageSizeChange={(size) =>
                licence ? setLicence({ ...licence, size, page: 1 }) : update({ size, page: 1 })
              }
            />
          )}
        </section>
      )}
    </>
  );
}

/**
 * The driver's licence search, as the Blazor list's "DL Number" and "DL State" filters, on its own: the whole number,
 * and the state if known. What is typed stays in this form's memory, never the URL or the history entry (the name
 * search's typed text goes there; an identifier must not). Its results replace the name search's until it is cleared
 * or the name search changes.
 */
function LicenceSearchForm({
  active,
  onSearch,
  onClear,
}: {
  active: boolean;
  onSearch: (number: string, stateId: string | undefined) => void;
  onClear: () => void;
}) {
  const [open, setOpen] = useState(false);
  // Open while its results show, so Clear is always at hand.
  const shown = open || active;
  const numberRef = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const [number, setNumber] = useState('');
  const [stateId, setStateId] = useState('');
  const [error, setError] = useState<string>();
  const states = usePicklistOptions(NamePicklists.state, 'Any state');
  const submit = (event: FormEvent) => {
    event.preventDefault();
    const typed = number.trim();
    // Name.DriversLicenseNumber holds at most 50 characters (the name form's limit); the field stops at 50 too.
    if (typed === '') {
      setError('Enter the license number.');
      return;
    }
    setError(undefined);
    // Stored in capitals (the forms upper-case it); the server matches either way.
    onSearch(typed.toUpperCase(), stateId || undefined);
  };
  return (
    <div className={styles.licence}>
      <Button
        variant="secondary"
        aria-expanded={shown}
        aria-controls="names-licence"
        isDisabled={active}
        onPress={() => setOpen((o) => !o)}
      >
        <IdCard aria-hidden="true" />
        Search by driver’s license
      </Button>
      <form
        id="names-licence"
        role="search"
        aria-label="Search names by driver’s license"
        className={styles.licenceForm}
        hidden={!shown}
        onSubmit={submit}
      >
        <TextField
          label="Driver’s license number"
          description="The whole number. It is not kept in the page’s address or history."
          value={number}
          onChange={setNumber}
          error={error}
          inputRef={numberRef}
          maxLength={50}
          autoComplete="off"
          autoCapitalize="characters"
          spellCheck={false}
          mono
        />
        <SelectField
          label="License state"
          options={states.options}
          selectedKey={stateId}
          onSelectionChange={setStateId}
        />
        <div className={styles.searchActions}>
          <Button type="submit" variant="primary">
            <Search aria-hidden="true" />
            Search
          </Button>
          {(active || number !== '' || stateId !== '') && (
            <Button
              variant="quiet"
              onPress={() => {
                setNumber('');
                setStateId('');
                setError(undefined);
                onClear();
                // The button goes with what it cleared: the number field takes the focus, ready for another.
                numberRef.current?.focus();
              }}
            >
              <X aria-hidden="true" />
              Clear
            </Button>
          )}
        </div>
      </form>
    </div>
  );
}

type FilterValues = Omit<NameListParams, 'sort' | 'desc' | 'page' | 'size'>;
const refineKeys = [
  'type',
  'org',
  'sex',
  'race',
  'hair',
  'eye',
  'dobFrom',
  'dobTo',
  'ageMin',
  'ageMax',
  'heightMin',
  'heightMax',
  'weightMin',
  'weightMax',
] as const satisfies readonly (keyof FilterValues)[];

function filterValues(p: NameListParams): FilterValues {
  const values: FilterValues = { q: p.q };
  for (const k of refineKeys) (values as Record<string, unknown>)[k] = p[k];
  return values;
}

function countFilters(p: NameListParams) {
  return [p.q, ...refineKeys.map((k) => p[k])].filter((v) => v !== undefined && v !== '').length;
}

function hasFilters(p: NameListParams) {
  return countFilters(p) > 0;
}

/** "" or a whole number within bounds; anything else is left out of the search (the URL schema does the same). */
function wholeNumber(value: string): number | undefined {
  if (!/^\d{1,4}$/.test(value.trim())) return undefined;
  return Number(value.trim());
}

function inRange(value: string, min: number, max: number) {
  const n = wholeNumber(value);
  return n !== undefined && n >= min && n <= max;
}

/**
 * The search. It applies on Search (or Enter), not on every keystroke, so a slow in-car connection is not flooded.
 * The name box comes first; the refine filters are one disclosure away and open by themselves when one is set.
 */
function SearchForm({ params, onApply }: { params: NameListParams; onApply: (f: FilterValues) => void }) {
  const [q, setQ] = useState(params.q ?? '');
  const [type, setType] = useState(params.type ?? '');
  const [org, setOrg] = useState(params.org ?? '');
  const { types: organizationTypes, error: organizationTypesError } = useOrganizationTypes();
  const [sex, setSex] = useState(params.sex ?? '');
  const [race, setRace] = useState(params.race ?? '');
  const [hair, setHair] = useState(params.hair ?? '');
  const [eye, setEye] = useState(params.eye ?? '');
  const [dobFrom, setDobFrom] = useState(params.dobFrom ?? '');
  const [dobTo, setDobTo] = useState(params.dobTo ?? '');
  const [ageMin, setAgeMin] = useState(params.ageMin?.toString() ?? '');
  const [ageMax, setAgeMax] = useState(params.ageMax?.toString() ?? '');
  const [hMin, setHMin] = useState(heightText(params.heightMin));
  const [hMax, setHMax] = useState(heightText(params.heightMax));
  const [wMin, setWMin] = useState(params.weightMin?.toString() ?? '');
  const [wMax, setWMax] = useState(params.weightMax?.toString() ?? '');
  const refineSet = refineKeys.some((k) => params[k] !== undefined);
  const [refineOpen, setRefineOpen] = useState(refineSet);

  const sexes = usePicklistOptions(NamePicklists.sex, 'Any');
  const races = usePicklistOptions(NamePicklists.race, 'Any');
  const hairs = usePicklistOptions(NamePicklists.hairColor, 'Any');
  const eyes = usePicklistOptions(NamePicklists.eyeColor, 'Any');

  const age = (v: string) => {
    const n = wholeNumber(v);
    return n !== undefined && n <= 120 ? n : undefined;
  };
  const typedRefine = [type, org, sex, race, hair, eye, dobFrom, dobTo, ageMin, ageMax, hMin, hMax, wMin, wMax].some(
    (v) => v !== '',
  );
  const picklistFailed = [sexes, races, hairs, eyes].some((p) => p.error);
  const minAge = age(ageMin);
  const maxAge = age(ageMax);

  // What the user typed that cannot be searched, by field. Nothing is dropped silently: a bad value is an error on its
  // field and the search waits for it (the bounds are the Blazor list's, and the validators' for height and weight).
  const [errors, setErrors] = useState<Partial<Record<string, string>>>({});
  const submit = (event: FormEvent) => {
    event.preventDefault();
    const found: Partial<Record<string, string>> = {};
    // An identifier is not a name: a licence number has its own search on this screen ("Search by driver’s license"),
    // and an SSN is not searched (spec, "Name search").
    // Business names may hold digits (7-Eleven, Route 66 Diner); an identifier's run of them may not be a name.
    if (looksLikeIdentifier(q))
      found.q =
        'That looks like an SSN or a license number, not a name. To find someone by driver’s license, use “Search by driver’s license”.';
    else if (tooManyNameWords(q)) found.q = tooManyNameWordsText;
    const ageError = 'A whole number from 0 to 120.';
    if (ageMin.trim() && minAge === undefined) found.ageMin = ageError;
    if (ageMax.trim() && maxAge === undefined) found.ageMax = ageError;
    const weightError = 'A whole number of pounds, 1 to 1000.';
    if (wMin.trim() && !inRange(wMin, 1, 1000)) found.wMin = weightError;
    if (wMax.trim() && !inRange(wMax, 1, 1000)) found.wMax = weightError;
    // A height is 1 to 120 inches, as the validators, typed as 510, 5-10, 5'10" or 70.
    const minHeightError = heightError(hMin);
    const maxHeightError = heightError(hMax);
    if (minHeightError) found.hMin = minHeightError;
    if (maxHeightError) found.hMax = maxHeightError;
    setErrors(found);
    if (Object.keys(found).length > 0) {
      if (Object.keys(found).some((k) => k !== 'q')) setRefineOpen(true);
      return;
    }
    onApply({
      q: q.trim() || undefined,
      type: type === 'Person' || type === 'Business' ? type : undefined,
      // An organization's type only with organizations (api.ts, organizationFilter).
      org: type === 'Business' && org ? org : undefined,
      sex: sex || undefined,
      race: race || undefined,
      hair: hair || undefined,
      eye: eye || undefined,
      dobFrom: dobFrom || undefined,
      dobTo: dobTo || undefined,
      ageMin: minAge,
      ageMax: maxAge,
      heightMin: heightInches(hMin) ?? undefined,
      heightMax: heightInches(hMax) ?? undefined,
      weightMin: wholeNumber(wMin),
      weightMax: wholeNumber(wMax),
    });
  };
  const clear = () => {
    for (const set of [
      setQ,
      setType,
      setOrg,
      setSex,
      setRace,
      setHair,
      setEye,
      setDobFrom,
      setDobTo,
      setAgeMin,
      setAgeMax,
    ])
      set('');
    for (const set of [setHMin, setHMax, setWMin, setWMax]) set('');
    // Every key set to undefined: the route merges the change into the current search, so a missing key would keep it.
    const empty: FilterValues = { q: undefined };
    for (const k of refineKeys) (empty as Record<string, unknown>)[k] = undefined;
    onApply(empty);
  };

  return (
    <form role="search" aria-label="Search names" className={styles.search} onSubmit={submit}>
      <div className={styles.searchMain}>
        <TextField
          label="Part of a name"
          {...typedAsName}
          enterKeyHint="search"
          help="A name or the start of one, last name first or not, with a birth year if you know it."
          placeholder="Garza, Ana or Garza 1985"
          type="search"
          value={q}
          onChange={setQ}
          error={errors.q}
          maxLength={100}
          autoComplete="off"
        />
        <div className={styles.searchActions}>
          <Button type="submit" variant="primary">
            <Search aria-hidden="true" />
            Search
          </Button>
          <Button
            variant="secondary"
            aria-expanded={refineOpen}
            aria-controls="names-refine"
            onPress={() => setRefineOpen((o) => !o)}
          >
            <SlidersHorizontal aria-hidden="true" />
            Refine
          </Button>
          {(q || refineSet || (params.q ?? '') !== '' || typedRefine) && (
            <Button variant="quiet" onPress={clear}>
              <X aria-hidden="true" />
              Clear
            </Button>
          )}
        </div>
      </div>
      <fieldset id="names-refine" className={styles.refine} hidden={!refineOpen}>
        <legend className={styles.refineTitle}>Refine by what you know</legend>
        {picklistFailed && (
          <p className={styles.muted} role="status">
            Some lists could not be loaded, so they offer only “Any”. Reload the page to try again.
          </p>
        )}
        <div className={styles.refineGrid}>
          <SelectField
            label="Type"
            options={[
              { id: '', label: 'People and organizations' },
              { id: 'Person', label: 'Person' },
              { id: 'Business', label: 'Organization' },
            ]}
            selectedKey={type}
            onSelectionChange={setType}
            className={styles.refineWide}
          />
          {type === 'Business' && (
            <SelectField
              label="Organization type"
              options={[
                { id: '', label: 'Any type' },
                { id: organizationTypeNotRecorded, label: 'Type not recorded' },
                ...organizationTypes.map((t) => ({ id: t.code, label: t.label })),
              ]}
              // A code from an address the list no longer offers is kept as itself, so the search still says what it holds.
              selectedKey={org}
              onSelectionChange={setOrg}
              className={styles.refineWide}
              description={
                organizationTypesError ? 'The types could not be loaded: reload the page to try again.' : undefined
              }
            />
          )}
          <SelectField label="Sex" options={sexes.options} selectedKey={sex} onSelectionChange={setSex} />
          <SelectField label="Race" options={races.options} selectedKey={race} onSelectionChange={setRace} />
          <SelectField label="Hair" options={hairs.options} selectedKey={hair} onSelectionChange={setHair} />
          <SelectField label="Eyes" options={eyes.options} selectedKey={eye} onSelectionChange={setEye} />
          <TextField
            label="Age from"
            value={ageMin}
            onChange={setAgeMin}
            inputMode="numeric"
            maxLength={3}
            description="0 to 120"
            error={errors.ageMin}
          />
          <TextField
            label="Age to"
            value={ageMax}
            onChange={setAgeMax}
            inputMode="numeric"
            maxLength={3}
            error={errors.ageMax}
            description={
              minAge !== undefined && maxAge !== undefined && minAge > maxAge ? 'Age from is above age to' : '0 to 120'
            }
          />
          <TextField label="Born from" type="date" value={dobFrom} onChange={setDobFrom} />
          <TextField label="Born to" type="date" value={dobTo} onChange={setDobTo} />
          <TextField
            label="Weight from (lb)"
            value={wMin}
            onChange={setWMin}
            inputMode="numeric"
            maxLength={4}
            error={errors.wMin}
          />
          <TextField
            label="Weight to (lb)"
            value={wMax}
            onChange={setWMax}
            inputMode="numeric"
            maxLength={4}
            error={errors.wMax}
          />
          <HeightField label="Height from" value={hMin} onChange={setHMin} error={errors.hMin} />
          <HeightField label="Height to" value={hMax} onChange={setHMax} error={errors.hMax} />
        </div>
      </fieldset>
    </form>
  );
}
