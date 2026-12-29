// Search by plate or VIN (POST /api/v1/vehicles/search/plate and /search/vin): a plate a witness half read ("7HX?2*"),
// a VIN off a dash. What is typed is kept in this component's state only. It is never put in the URL (the address,
// browser history and proxy logs keep that), never in the history entry's state, never in the query cache and never
// in browser storage: the request is sent directly, and leaving the screen forgets it (D21).
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { Search, X } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { DataTable } from '../../components/DataTable';
import { Pager } from '../../components/Pager';
import { ProblemMessage } from '../../components/ProblemMessage';
import { SelectField, TextField } from '../../components/fields';
import { typedInCapitals } from '../../components/keyboardKinds';
import { VehiclePicklists, searchByPlate, searchByVin, type VehiclePage } from './api';
import { useCodeList } from './VehicleFields';
import { searchColumns } from './vehicleColumns';
import { normalizeNumber, plateLimits, vinLimits } from './vin';
import styles from './vehicles.module.css';

type By = 'plate' | 'vin';

interface Searched {
  by: By;
  text: string;
  state: string | null;
  page: number;
  size: number;
}

/** SearchVehiclesByPlateQuery: at least four known letters and digits (`?` and `*` stand for unknown ones). */
export const minimumPlateKnown = 4;
/** SearchVehiclesByVinQuery: a whole VIN from five characters, or its last six to eight. */
export const minimumVinSearch = 5;

/** What is wrong with the typed text for its search, before it is sent; undefined when it can be sent. */
export function searchIssue(by: By, text: string): string | undefined {
  if (by === 'plate') {
    const known = normalizeNumber(text)?.length ?? 0;
    return known >= minimumPlateKnown
      ? undefined
      : `Enter at least ${minimumPlateKnown} letters and digits of the plate; use ? for one unknown character and * for any number.`;
  }
  const known = normalizeNumber(text)?.length ?? 0;
  return known >= minimumVinSearch ? undefined : 'Enter the whole VIN, or at least its last 6 letters and digits.';
}

export function VehicleSearch() {
  const [by, setBy] = useState<By>('plate');
  const [text, setText] = useState('');
  const [state, setState] = useState('');
  const [fieldError, setFieldError] = useState<string>();
  const [searched, setSearched] = useState<Searched>();
  const [result, setResult] = useState<{ for: Searched; page: VehiclePage }>();
  const [error, setError] = useState<{ for: Searched; error: unknown }>();
  const input = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const states = useCodeList(VehiclePicklists.state);

  useEffect(() => {
    if (!searched) return;
    const controller = new AbortController();
    const request =
      searched.by === 'plate'
        ? searchByPlate(searched.text, searched.state, searched.page, searched.size, controller.signal)
        : searchByVin(searched.text, searched.page, searched.size, controller.signal);
    request.then(
      (page) => setResult({ for: searched, page }),
      (e: unknown) => {
        if (controller.signal.aborted) return;
        // A refused search belongs on the field; anything else is the panel's.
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
    const issue = searchIssue(by, text);
    if (issue) {
      setFieldError(issue);
      input.current?.focus();
      return;
    }
    setFieldError(undefined);
    setSearched({
      by,
      text: text.trim(),
      state: by === 'plate' && state.trim() ? state.trim() : null,
      page: 1,
      size: searched?.size ?? 25,
    });
  };

  const clear = () => {
    setText('');
    setState('');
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
    <section className={styles.card} aria-labelledby="vehicle-search-title">
      <h2 id="vehicle-search-title" className={styles.cardTitle}>
        Search by plate or VIN
      </h2>
      <form role="search" aria-label="Search by plate or VIN" onSubmit={submit} className={styles.stack}>
        <SelectField
          label="Search by"
          options={[
            { id: 'plate', label: 'Plate' },
            { id: 'vin', label: 'VIN' },
          ]}
          selectedKey={by}
          onSelectionChange={(k) => {
            setBy(k === 'vin' ? 'vin' : 'plate');
            setFieldError(undefined);
          }}
        />
        <TextField
          label={by === 'plate' ? 'Plate' : 'VIN'}
          {...typedInCapitals}
          type="search"
          inputRef={input}
          value={text}
          onChange={setText}
          mono
          autoComplete="off"
          maxLength={by === 'plate' ? plateLimits.asTyped : vinLimits.asTyped}
          description={
            by === 'plate'
              ? `At least ${minimumPlateKnown} letters and digits. Not kept in the address.`
              : 'The whole VIN, or its last 6 to 8 characters. Not kept in the address.'
          }
          help={by === 'plate' ? '? for one unknown character, * for any run.' : undefined}
          error={fieldError}
        />
        {by === 'plate' &&
          (states.typed ? (
            <TextField
              label="Plate state (optional)"
              {...typedInCapitals}
              value={state}
              onChange={(v) => setState(v.toUpperCase())}
              maxLength={10}
              autoComplete="off"
              help="The US postal code (TX). A plate recorded with its state unknown still fits."
            />
          ) : (
            <SelectField
              label="Plate state"
              options={[
                { id: '', label: 'Any state' },
                ...(states.items ?? []).map((s) => ({ id: s.value, label: `${s.value} · ${s.label}` })),
              ]}
              selectedKey={state}
              onSelectionChange={setState}
              help="A plate recorded with its state unknown still fits."
            />
          ))}
        <div className={styles.filterActions}>
          <Button type="submit" variant="secondary" isDisabled={loading}>
            <Search aria-hidden="true" />
            Search
          </Button>
          {(searched || text) && (
            <Button variant="quiet" onPress={clear}>
              <X aria-hidden="true" />
              Clear
            </Button>
          )}
        </div>
      </form>
      {failed !== undefined && <ProblemMessage error={failed} action="Could not search the vehicles" />}
      <p role="status" className={styles.muted}>
        {page && !loading
          ? page.totalCount === 0
            ? `No vehicle has ${result?.for.by === 'vin' ? 'that VIN' : 'a plate that fits'}.`
            : `${page.totalCount.toLocaleString()} ${page.totalCount === 1 ? 'vehicle' : 'vehicles'} found, newest first.`
          : ''}
      </p>
      {page && page.totalCount > 0 && (
        <div className={styles.listCard}>
          <DataTable
            label="Vehicles found by plate or VIN"
            columns={searchColumns}
            rows={page.items}
            rowKey={(v) => v.id}
            rowHref={(v) => `/app/vehicles/${v.id}`}
            isLoading={loading}
          />
          <Pager
            label="Plate or VIN search pages"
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
