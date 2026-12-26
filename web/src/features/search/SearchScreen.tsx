// Search all records (roadmap 1.14, Screens): one box over the name, location, vehicle and property indices, the
// reports and the field contacts, each group the server searched in its own section with its count, every row a link to the record's screen.
// The server decides everything: which kinds are searched (the reader's own reads), which records are shown and counted,
// and a protected victim's name (shown with the pseudonym beside it to a holder, left out for anyone else). This screen
// adds no rule. The term is in the history entry's state, never the URL (#342); the kind and page are URL parameters.
// A search is sent only when the user asks (A7, api.ts): the entry's `run` request, set by the form, "More", the pager
// and the palette, is sent once and taken off the entry, so Back shows the results still in memory, or asks the user to
// press Search again. Organizations (1.14 PR 6) show their type and closed date, and their own view has a type filter,
// kept in the URL as a code (`org`), since it is not typed text.
import { useEffect, useId, useState, type FormEvent, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { Link } from 'react-aria-components';
import { ArrowLeft, Search } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { PageHeader } from '../../components/PageHeader';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { SelectField, TextField } from '../../components/fields';
import { typedSearchState } from '../../components/typedSearch';
import { formatWallDate } from '../../time/wallClock';
import { organizationTypeNotRecorded } from '../names/api';
import { useOrganizationTypes } from '../names/organizations/organizationTypes';
import {
  kindLabel,
  kindList,
  runSearch,
  searchItemHref,
  searchKeys,
  searchQuery,
  type SearchGroup,
  type SearchItem,
  type SearchKind,
  type SearchParams,
  type SearchResult,
} from './api';
import { maxTermLength, typedSearchList, type SearchScreenParams, type SearchUrl } from './listSearch';
import styles from './search.module.css';

/** The validator's words for an empty term (SearchTermReader.Refusal): no request is sent for one. */
export const emptyTermMessage = 'Enter something to search for.';

export function SearchScreen({ params }: { params: SearchScreenParams }) {
  const navigate = useNavigate({ from: '/search' });
  const queryClient = useQueryClient();
  const search: SearchParams = {
    term: params.term,
    kind: params.kind,
    page: params.page,
    size: params.size,
    org: params.org,
  };
  const { data, error, isFetching } = useQuery(searchQuery(search));
  const hasTerm = search.term !== '';

  useEffect(() => {
    document.title = 'Search — Authority Records';
  }, []);

  // The entry's request to search: sent once, then taken off the entry (replaced, so Back is unchanged), so that coming
  // back to it, or reloading it, never searches by itself. Its error is the query's, shown below.
  const { run, term, kind, page, size, org } = params;
  useEffect(() => {
    if (!run) return;
    if (term) runSearch(queryClient, { term, kind, page, size, org }).catch(() => undefined);
    void navigate({
      search: (prev: SearchUrl) => prev,
      state: typedSearchState(typedSearchList, term ? { term } : {}),
      replace: true,
    });
  }, [run, term, kind, page, size, org, queryClient, navigate]);

  /**
   * Ask for a search: the term into the entry's state with its request to run, the kind and page into the URL. With
   * `unlessKept`, a search whose results the cache still holds is shown from it, not sent again (each search is an
   * audit row naming every record it returned, D16).
   */
  const ask = (next: { term: string; url: SearchUrl }, unlessKept = false) => {
    // Kept only as answered: a search sent again that failed keeps its earlier rows but shows the failure.
    const kept =
      unlessKept &&
      queryClient.getQueryState(
        searchKeys.run({
          term: next.term,
          kind: next.url.kind,
          page: next.url.page ?? 1,
          size: next.url.size ?? 50,
          org: next.url.org,
        }),
      )?.status === 'success';
    const same =
      next.term === params.term &&
      next.url.kind === params.kind &&
      (next.url.page ?? 1) === params.page &&
      (next.url.size ?? 50) === params.size &&
      next.url.org === params.org;
    void navigate({
      search: next.url,
      state: typedSearchState(typedSearchList, kept ? { term: next.term } : { term: next.term, run: 1 }),
      // The same search again replaces its own entry, so Back does not step through repeats.
      replace: same,
    });
  };

  const sizeInUrl = params.size === 50 ? undefined : params.size;
  const showKind = (k: SearchKind) => ask({ term: params.term, url: { kind: k } });
  // Back to every kind: usually still in memory from the search that led here.
  const showAll = () => ask({ term: params.term, url: {} }, true);
  const showPage = (p: number) =>
    ask({ term: params.term, url: { kind: params.kind, page: p, size: sizeInUrl, org: params.org } });
  const showSize = (s: number) =>
    ask({ term: params.term, url: { kind: params.kind, size: s === 50 ? undefined : s, org: params.org } });
  // A type chosen is a new search from its first page (each one is an audit row, D16), never sent for the same type.
  const showOrg = (o: string | undefined) => {
    if (o === params.org) return;
    ask({ term: params.term, url: { kind: params.kind, size: sizeInUrl, org: o } });
  };

  const termError = validationMessage(error);
  const pending = params.run || isFetching;
  const result = pending ? undefined : data;

  return (
    <>
      <PageHeader title="Search" meta="Names, organizations, locations, vehicles, property and reports you can open" />
      <SearchForm
        term={params.term}
        serverError={pending ? undefined : termError}
        onSearch={(t) => ask({ term: t, url: {} })}
      />
      <p role="status" className="sr-only">
        {pending && hasTerm ? 'Searching…' : result && !error ? announce(result, params.kind) : ''}
      </p>
      {!hasTerm ? (
        <p className={styles.hint}>
          Type a name (“Last, First” works, and a year of birth), a record, report, citation or field contact number, a
          plate, VIN or serial, an address, or a date of birth, then press Search.
        </p>
      ) : pending ? (
        <p className={styles.hint} aria-hidden="true">
          Searching…
        </p>
      ) : error ? (
        termError ? null : (
          <ProblemMessage error={error} action="The search did not complete" />
        )
      ) : !result ? (
        <StatusMessage kind="info">Press Search to run it again.</StatusMessage>
      ) : params.kind ? (
        <KindView
          result={result}
          kind={params.kind}
          page={params.page}
          size={params.size}
          org={params.org}
          onAll={showAll}
          onPage={showPage}
          onSize={showSize}
          onOrg={showOrg}
        />
      ) : (
        <AllKindsView result={result} onMore={showKind} />
      )}
    </>
  );
}

/** The box and its button. The field keeps what the user typed until the entry's term changes from outside (Back). */
function SearchForm({
  term,
  serverError,
  onSearch,
}: {
  term: string;
  serverError: string | undefined;
  onSearch: (term: string) => void;
}) {
  const [value, setValue] = useState(term);
  const [shown, setShown] = useState(term);
  const [blank, setBlank] = useState(false);
  if (shown !== term) {
    setShown(term);
    setValue(term);
  }
  const submit = (event: FormEvent) => {
    event.preventDefault();
    const typed = value.trim();
    setBlank(typed === '');
    if (typed) onSearch(typed);
  };
  return (
    <form role="search" aria-label="Search all records" className={styles.form} onSubmit={submit}>
      <TextField
        label="Search for"
        type="search"
        value={value}
        onChange={(v) => {
          setValue(v);
          setBlank(false);
        }}
        maxLength={maxTermLength}
        enterKeyHint="search"
        error={blank ? emptyTermMessage : serverError}
        className={styles.field}
      />
      <Button type="submit" variant="primary">
        <Search aria-hidden="true" />
        Search
      </Button>
    </form>
  );
}

/** Every group's first rows, in the order the server searched them, then the kinds that found nothing. */
function AllKindsView({ result, onMore }: { result: SearchResult; onMore: (kind: SearchKind) => void }) {
  if (result.groups.length === 0) return <NothingFound kinds={result.searchedKinds} />;
  const found = new Set(result.groups.map((g) => g.kind));
  const missed = result.searchedKinds.filter((k) => !found.has(k));
  return (
    <div className={styles.groups}>
      {result.groups.map((group) => (
        <GroupSection key={group.kind} group={group} count={countText(group)}>
          {group.countIsCapped && (
            <Button variant="secondary" onPress={() => onMore(group.kind as SearchKind)}>
              More {kindLabel(group.kind).toLowerCase()}
            </Button>
          )}
        </GroupSection>
      ))}
      {missed.length > 0 && <p className={styles.hint}>Nothing found in {kindList(missed)}.</p>}
      <ContactSearchHint missed={missed} />
    </div>
  );
}

/** One kind, paged, counted up to the server's cap; the organizations with their type filter. */
function KindView({
  result,
  kind,
  page,
  size,
  org,
  onAll,
  onPage,
  onSize,
  onOrg,
}: {
  result: SearchResult;
  kind: SearchKind;
  page: number;
  size: number;
  org: string | undefined;
  onAll: () => void;
  onPage: (page: number) => void;
  onSize: (size: number) => void;
  onOrg: (org: string | undefined) => void;
}) {
  const group = result.groups.find((g) => g.kind === kind);
  return (
    <div className={styles.groups}>
      <div>
        <Button variant="quiet" onPress={onAll}>
          <ArrowLeft aria-hidden="true" />
          All kinds
        </Button>
      </div>
      {/* Only where the organizations were searched: a reader who cannot read names has no such group and no types. */}
      {kind === 'Organization' && result.searchedKinds.includes('Organization') && (
        <OrganizationTypeFilter org={org} onOrg={onOrg} />
      )}
      {!group ? (
        <NothingFound kinds={result.searchedKinds} />
      ) : (
        <GroupSection group={group} count={countText(group)}>
          {group.items.length === 0 && <p className={styles.hint}>No results on this page.</p>}
          <Pager
            label={`${kindLabel(kind)} pages`}
            page={page}
            pageSize={size}
            totalCount={group.count}
            onPageChange={onPage}
            onPageSizeChange={onSize}
          />
        </GroupSection>
      )}
    </div>
  );
}

/**
 * The organizations' type (roadmap 1.13, D2), as the Names list offers it: any type, a type, or those whose type is not
 * recorded. The labels are the server's (GET /names/organization-types).
 */
function OrganizationTypeFilter({ org, onOrg }: { org: string | undefined; onOrg: (org: string | undefined) => void }) {
  const { types, error } = useOrganizationTypes();
  // The server finds a type in any letter case, so an address typed as `?org=school` shows its type as chosen too.
  const selectedKey =
    org === undefined || org === organizationTypeNotRecorded
      ? (org ?? '')
      : (types.find((t) => t.code.toLowerCase() === org.toLowerCase())?.code ?? org);
  return (
    <SelectField
      label="Organization type"
      className={styles.filter}
      options={[
        { id: '', label: 'Any type' },
        { id: organizationTypeNotRecorded, label: 'Type not recorded' },
        ...types.map((t) => ({ id: t.code, label: t.label })),
      ]}
      selectedKey={selectedKey}
      onSelectionChange={(key) => onOrg(key || undefined)}
      description={error ? 'The types could not be loaded: reload the page to try again.' : undefined}
    />
  );
}

function NothingFound({ kinds }: { kinds: readonly string[] }) {
  return (
    <div className={styles.empty}>
      <p className={styles.emptyTitle}>Nothing you can open matches.</p>
      <p className={styles.hint}>
        {kinds.length > 0 ? `Searched ${kindList(kinds)}.` : 'You cannot open any record of this kind.'}
      </p>
      <ContactSearchHint missed={kinds} />
    </div>
  );
}

/**
 * The box finds a field contact by its number alone (1.17, D22), so "nothing found" of a name would read as none on file. The
 * server searches that kind only for a reader of contacts, who may open their own search.
 */
function ContactSearchHint({ missed }: { missed: readonly string[] }) {
  if (!missed.includes('FieldContact')) return null;
  return (
    <p className={styles.hint}>
      Field contacts are found here by their number only.{' '}
      <Link href="/app/field-contacts/search">Find one by person, plate or place</Link>.
    </p>
  );
}

function GroupSection({ group, count, children }: { group: SearchGroup; count: string; children?: ReactNode }) {
  const id = useId();
  return (
    <section className={styles.group} aria-labelledby={id}>
      {/* One line of inline text, so its name is "Persons, 10" (flex items would each be read apart). */}
      <h2 id={id} className={styles.groupTitle}>
        {`${kindLabel(group.kind)}, `}
        <span className={styles.count}>{count}</span>
      </h2>
      {group.items.length > 0 && (
        <ul className={styles.list} aria-label={kindLabel(group.kind)}>
          {group.items.map((item) => (
            <ResultRow key={item.recordId} item={item} />
          ))}
        </ul>
      )}
      {children}
    </section>
  );
}

function ResultRow({ item }: { item: SearchItem }) {
  const href = searchItemHref(item);
  const numbered = item.title.startsWith('#');
  return (
    <li className={styles.item}>
      <div className={styles.itemMain}>
        {href ? (
          <Link href={href} className={styles.title}>
            {item.title}
          </Link>
        ) : (
          <span className={styles.title}>{item.title}</span>
        )}
        {item.pseudonym && (
          // Roadmap 1.27, D13: a holder sees the true name with the pseudonym beside it, and the view is audited.
          <span className={styles.pseudonym}>
            Pseudonym on file: use {item.pseudonym} on anything that leaves. Your view of the true name is recorded.
          </span>
        )}
      </div>
      <div className={styles.itemMeta}>
        {!numbered && (
          <span className={styles.mono}>
            {item.kind === 'Case' ? 'Incident #' : '#'}
            {item.recordNumber}
          </span>
        )}
        {item.kind === 'Organization' && <OrganizationFacts item={item} />}
        {item.details.map((d) => (
          <span key={d}>{d}</span>
        ))}
        {item.date && <span>{formatWallDate(item.date)}</span>}
        {item.status && <span className={styles.status}>{statusText(item.status)}</span>}
        {item.soundsLike && item.matchedOn !== 'Sounds like' && <span className={styles.matched}>Sounds like</span>}
        <span className={styles.matched}>Matched: {item.matchedOn}</span>
      </div>
    </li>
  );
}

/** An organization's type and, once it closed, the day (roadmap 1.13, D2, D5), as the Names list shows them. */
function OrganizationFacts({ item }: { item: SearchItem }) {
  const { labelOf } = useOrganizationTypes();
  return (
    <>
      <span>{item.organizationType ? labelOf(item.organizationType) : 'Type not recorded'}</span>
      {item.closedOn && <span className={styles.closed}>Closed on {formatWallDate(item.closedOn)}</span>}
    </>
  );
}

/**
 * A group's count as its header says it (A9): without a kind the rows are all of them, or there are "more than N"
 * (the agency's SearchResultsPerGroup); with one, counted up to the server's cap.
 */
export function countText(group: Pick<SearchGroup, 'count' | 'countIsCapped'>): string {
  return group.countIsCapped ? `more than ${group.count}` : String(group.count);
}

/** What the live region says when a search ends: the counts, or that nothing matched. */
export function announce(result: SearchResult, kind: SearchKind | undefined): string {
  const groups = kind ? result.groups.filter((g) => g.kind === kind) : result.groups;
  if (groups.length === 0) return 'Nothing you can open matches.';
  return `Found ${groups.map((g) => `${kindLabel(g.kind).toLowerCase()}, ${countText(g)}`).join('; ')}.`;
}

/** The term's own validation message (400, keyed Term), shown on the field rather than as a page error. */
function validationMessage(error: unknown): string | undefined {
  if (!(error instanceof ApiProblem) || error.problem.code !== ProblemCodes.validation) return undefined;
  const errors = error.problem.errors ?? {};
  return (errors.Term ?? errors.term)?.[0];
}

/** A status code in words: "ReturnedUnserved" as "Returned unserved". */
function statusText(status: string): string {
  const words = status.replace(/([a-z])([A-Z])/g, '$1 $2');
  return words.charAt(0) + words.slice(1).toLowerCase();
}
