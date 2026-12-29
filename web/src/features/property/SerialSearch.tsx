// Search by part of a serial or owner-applied number (POST /api/v1/property/serial-search): a partly legible serial,
// a number from a pawn ticket. The number is kept in this component's state only. It is never put in the URL (the
// address, browser history and proxy logs keep that), never in the history entry's state, never in the query cache
// and never in browser storage: the request is sent directly, and leaving the screen forgets it.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { Search, X } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { TextField } from '../../components/fields';
import { typedInCapitals } from '../../components/keyboardKinds';
import { searchBySerial, type PropertyListItem, type PropertyPage } from './api';
import { itemTitle, serialText } from './display';
import { isMatchable, minimumMatchLength, propertyLimits } from './propertyForm';
import styles from './property.module.css';

interface Searched {
  fragment: string;
  page: number;
  size: number;
}

const columns: DataColumn<PropertyListItem>[] = [
  {
    id: 'item',
    header: 'Item',
    isRowHeader: true,
    phone: 'title',
    cell: (p) => <span className={styles.name}>{itemTitle(p)}</span>,
  },
  { id: 'recordNumber', header: 'Record #', cell: (p) => <span className={styles.mono}>{p.recordNumber}</span> },
  {
    id: 'serial',
    header: 'Serial number',
    phoneLabel: 'Serial',
    cell: (p) => <span className={styles.mono}>{serialText(p)}</span>,
  },
];

export function SerialSearch() {
  const [text, setText] = useState('');
  const [fieldError, setFieldError] = useState<string>();
  const [searched, setSearched] = useState<Searched>();
  const [result, setResult] = useState<{ for: Searched; page: PropertyPage }>();
  const [error, setError] = useState<{ for: Searched; error: unknown }>();
  const input = useRef<HTMLInputElement & HTMLTextAreaElement>(null);

  useEffect(() => {
    if (!searched) return;
    const controller = new AbortController();
    searchBySerial(searched.fragment, searched.page, searched.size, controller.signal).then(
      (page) => setResult({ for: searched, page }),
      (e: unknown) => {
        if (controller.signal.aborted) return;
        // A refused fragment belongs on the field; anything else is the panel's.
        if (e instanceof ApiProblem && e.code === ProblemCodes.validation) {
          setFieldError(
            Object.values(e.problem.errors ?? {})
              .flat()
              .join(' ') || e.problem.detail,
          );
          setSearched(undefined);
          setResult(undefined);
        } else setError({ for: searched, error: e });
      },
    );
    return () => controller.abort();
  }, [searched]);

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (!isMatchable(text)) {
      setFieldError(`Enter at least ${minimumMatchLength} letters and digits of the number.`);
      input.current?.focus();
      return;
    }
    setFieldError(undefined);
    setSearched({ fragment: text.trim(), page: 1, size: searched?.size ?? 25 });
  };

  const clear = () => {
    setText('');
    setSearched(undefined);
    setResult(undefined);
    setFieldError(undefined);
    setError(undefined);
    input.current?.focus();
  };

  // Waiting while the answer on screen is not for the search asked (and it has not failed).
  const loading = searched !== undefined && result?.for !== searched && error?.for !== searched;
  const failed = searched !== undefined && error?.for === searched ? error.error : undefined;
  const page = result?.page;
  return (
    <section className={styles.card} aria-labelledby="serial-search-title">
      <h2 id="serial-search-title" className={styles.cardTitle}>
        Search by number
      </h2>
      <form
        role="search"
        aria-label="Search by serial or owner-applied number"
        onSubmit={submit}
        className={styles.stack}
      >
        <TextField
          label="Serial or owner-applied number contains"
          {...typedInCapitals}
          type="search"
          inputRef={input}
          value={text}
          onChange={setText}
          mono
          autoComplete="off"
          maxLength={propertyLimits.serialAsMarked}
          description={`At least ${minimumMatchLength} letters and digits. The number is not kept in the address.`}
          error={fieldError}
        />
        <div className={styles.filterActions}>
          <Button type="submit" variant="secondary" isDisabled={loading}>
            <Search aria-hidden="true" />
            Search numbers
          </Button>
          {(searched || text) && (
            <Button variant="quiet" onPress={clear}>
              <X aria-hidden="true" />
              Clear
            </Button>
          )}
        </div>
      </form>
      {failed !== undefined && <ProblemMessage error={failed} action="Could not search the numbers" />}
      <p role="status" className={styles.muted}>
        {page && !loading
          ? page.totalCount === 0
            ? 'No identifiable item has a number containing that.'
            : `${page.totalCount.toLocaleString()} ${page.totalCount === 1 ? 'item' : 'items'} found, newest first.`
          : ''}
      </p>
      {page && page.totalCount > 0 && (
        <div className={styles.listCard}>
          <DataTable
            label="Items found by number"
            columns={columns}
            rows={page.items}
            rowKey={(p) => p.id}
            rowHref={(p) => `/app/property/${p.id}`}
            isLoading={loading}
          />
          <Pager
            label="Number search pages"
            page={page.pageNumber}
            pageSize={page.pageSize}
            totalCount={page.totalCount}
            onPageChange={(p) => result && setSearched({ ...result.for, page: p })}
            onPageSizeChange={(size) => result && setSearched({ ...result.for, size, page: 1 })}
          />
        </div>
      )}
    </section>
  );
}
