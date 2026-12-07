// Finds the vehicle to put on a report: by plate, by VIN, or by its record number. A plate or VIN is searched with a
// POST (POST /vehicles/search/plate, /search/vin) and kept in this component's state, never in a URL, a query key or
// browser storage (D21). A record number is a GET (/vehicles/by-number/{n}): it is the index's own number, not one that
// identifies the vehicle outside it.
import { useEffect, useState } from 'react';
import { ExternalLink } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { ProblemMessage } from '../../components/ProblemMessage';
import { SearchComboBox } from '../../components/SearchComboBox';
import { SelectField } from '../../components/fields';
import { useDebounced } from '../../components/useDebounced';
import { searchByPlate, searchByVin, vehicleByNumber } from './api';
import { colourText, plateText, vehicleTitle } from './display';
import { searchIssue } from './VehicleSearch';
import styles from './vehicles.module.css';

/** A vehicle chosen: enough to name it and to say whether it is in the shared index (D1). */
export interface ChosenVehicle {
  id: string;
  recordNumber: number;
  title: string;
  plate?: string | undefined;
  isIdentified: boolean;
}

const findBy = [
  { id: 'plate', label: 'Plate' },
  { id: 'vin', label: 'VIN' },
  { id: 'number', label: 'Record number' },
] as const;
type FindBy = (typeof findBy)[number]['id'];

type Answer = { for: string; by: FindBy; items: ChosenVehicle[]; error?: unknown };

export function VehiclePicker({
  id,
  onChoose,
  error,
}: {
  id: string;
  onChoose: (vehicle: ChosenVehicle) => void;
  error?: string | undefined;
}) {
  const [by, setBy] = useState<FindBy>('plate');
  const [text, setText] = useState('');
  const term = useDebounced(text.trim());
  const [answer, setAnswer] = useState<Answer>();
  const ready = (t: string) => (by === 'number' ? /^\d+$/.test(t) : searchIssue(by, t) === undefined);

  useEffect(() => {
    if (!ready(term)) return;
    const controller = new AbortController();
    const asked = { for: term, by };
    const request: Promise<ChosenVehicle[]> =
      by === 'number'
        ? vehicleByNumber(Number(term), controller.signal).then((v) => [
            {
              id: v.id,
              recordNumber: v.recordNumber,
              title: vehicleTitle(v),
              plate: v.plates.find((p) => p.isCurrent && !p.isRemoved)?.number,
              isIdentified: v.isIdentified,
            },
          ])
        : (by === 'plate'
            ? searchByPlate(term, null, 1, 10, controller.signal)
            : searchByVin(term, 1, 10, controller.signal)
          ).then((page) =>
            page.items.map((v) => ({
              id: v.id,
              recordNumber: v.recordNumber,
              title: [vehicleTitle(v), colourText(v.primaryColorLabel || v.primaryColorCode)]
                .filter(Boolean)
                .join(' · '),
              plate: v.currentPlateNumber ? plateText(v.currentPlateNumber, v.currentPlateStateCode) : undefined,
              isIdentified: v.isIdentified,
            })),
          );
    request.then(
      (items) => setAnswer({ ...asked, items }),
      (e: unknown) => {
        if (controller.signal.aborted) return;
        // A refused term (400) or a number with no vehicle (404) just finds nothing.
        const nothing =
          e instanceof ApiProblem && (e.code === ProblemCodes.validation || e.code === ProblemCodes.notFound);
        setAnswer({ ...asked, items: [], error: nothing ? undefined : e });
      },
    );
    return () => controller.abort();
    // `ready` reads `by`, which is a dependency already.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [term, by]);

  const current = text.trim();
  const answered = answer && answer.for === current && answer.by === by ? answer : undefined;
  const items = ready(current) ? (answered?.items ?? []) : [];
  const loading = ready(current) && answered === undefined;
  return (
    <div className={styles.stack}>
      <div className={styles.fieldGrid}>
        <SelectField
          label="Find the vehicle by"
          options={findBy.map((f) => ({ id: f.id, label: f.label }))}
          selectedKey={by}
          onSelectionChange={(k) => {
            setBy(k === 'vin' ? 'vin' : k === 'number' ? 'number' : 'plate');
            setText('');
          }}
        />
        <SearchComboBox<ChosenVehicle>
          id={id}
          label="Vehicle in the index"
          isRequired
          description={
            by === 'plate'
              ? 'At least 4 letters and digits of the plate; ? for one unknown character, * for any run.'
              : by === 'vin'
                ? 'The whole VIN, or its last 6 to 8 characters.'
                : 'The vehicle’s record number.'
          }
          error={error}
          inputValue={text}
          onInputChange={setText}
          items={items}
          getKey={(v) => v.id}
          textValue={(v) => `No. ${v.recordNumber} ${v.title}`}
          renderItem={(v) => (
            <span>
              <strong>{v.title}</strong>
              <span className={styles.muted}>
                {' '}
                · No. {v.recordNumber}
                {v.plate ? ` · ${v.plate}` : ''}
              </span>
            </span>
          )}
          onChoose={(v) => {
            onChoose(v);
            setText('');
          }}
          isLoading={loading}
          emptyText="No vehicle found. Try another way to find it."
          minLength={by === 'number' ? 1 : 4}
        />
      </div>
      {answered?.error !== undefined && (
        <ProblemMessage error={answered.error} action="Could not search the vehicles" />
      )}
      <p className={styles.muted}>
        Not in the index yet?{' '}
        <a href="/app/vehicles/new" target="_blank" rel="noreferrer">
          Add a new vehicle
          <ExternalLink aria-hidden="true" width="0.9em" height="0.9em" />
          <span className="sr-only"> (opens in a new tab)</span>
        </a>
        , then find it here.
      </p>
    </div>
  );
}
