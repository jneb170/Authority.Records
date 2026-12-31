// Finds the vehicle to put on a report: by plate, by VIN, or by its record number. A plate or VIN is searched with a
// POST (POST /vehicles/search/plate, /search/vin) and kept in this component's state, never in a URL, a query key or
// browser storage (D21). A record number is a GET (/vehicles/by-number/{n}): it is the index's own number, not one that
// identifies the vehicle outside it. That read opens the vehicle (an audited view), so it is sent only when the user
// asks for it (Find, or Enter in the field), never for each pause in typing, which would open vehicles No. 4, 48 and
// 482 on the way to 4821.
import { useEffect, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { ExternalLink, Search } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { ProblemMessage } from '../../components/ProblemMessage';
import { SearchComboBox } from '../../components/SearchComboBox';
import { Button } from '../../components/Button';
import { SelectField, TextField } from '../../components/fields';
import { useDebounced } from '../../components/useDebounced';
import { typedInDigits } from '../../components/keyboardKinds';
import { searchByPlate, searchByVin, vehicleByNumber, vehicleKeys, type VehicleListItem } from './api';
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
  /** What it is, each part by itself, in the index's words; an empty one is not recorded. */
  described: { year: string; make: string; model: string; color: string; kind: string };
}

const describedOf = (
  v: Pick<
    VehicleListItem,
    'modelYear' | 'makeLabel' | 'makeCode' | 'model' | 'primaryColorLabel' | 'primaryColorCode' | 'vehicleTypeCode'
  >,
): ChosenVehicle['described'] => ({
  year: v.modelYear ? String(v.modelYear) : '',
  make: v.makeLabel || v.makeCode || '',
  model: v.model ?? '',
  color: v.primaryColorLabel || v.primaryColorCode || '',
  kind: v.vehicleTypeCode ?? '',
});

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
  isRequired = true,
  onTypeNew,
  canAdd = true,
}: {
  id: string;
  onChoose: (vehicle: ChosenVehicle) => void;
  error?: string | undefined;
  /** False where a vehicle need not be chosen, or can be described instead. */
  isRequired?: boolean;
  /** Where a vehicle not in the index is typed on the same page: with the plate or the VIN typed here, so it is not typed twice. */
  onTypeNew?: ((typed: { plateNumber?: string; vin?: string }) => void) | undefined;
  /** False where the user may not add a vehicle: nothing is offered then. */
  canAdd?: boolean;
}) {
  const [by, setBy] = useState<FindBy>('plate');
  const [text, setText] = useState('');
  const term = useDebounced(text.trim());
  const [answer, setAnswer] = useState<Answer>();
  const [numberError, setNumberError] = useState<string>();
  const [numberProblem, setNumberProblem] = useState<unknown>();
  const [finding, setFinding] = useState(false);
  const findingNow = useRef(false);
  // Counts lookups and changes of the number or mode: an answer whose count is not the latest is for an old question.
  const lookup = useRef(0);
  const queryClient = useQueryClient();
  const searchable = (t: string) => by !== 'number' && searchIssue(by, t) === undefined;

  useEffect(() => {
    if (by === 'number' || searchIssue(by, term) !== undefined) return;
    const controller = new AbortController();
    const asked = { for: term, by };
    (by === 'plate' ? searchByPlate(term, null, 1, 10, controller.signal) : searchByVin(term, 1, 10, controller.signal))
      .then((page) =>
        page.items.map((v) => ({
          id: v.id,
          recordNumber: v.recordNumber,
          title: [vehicleTitle(v), colourText(v.primaryColorLabel || v.primaryColorCode)].filter(Boolean).join(' · '),
          plate: v.currentPlateNumber ? plateText(v.currentPlateNumber, v.currentPlateStateCode) : undefined,
          isIdentified: v.isIdentified,
          described: describedOf(v),
        })),
      )
      .then(
        (items) => setAnswer({ ...asked, items }),
        (e: unknown) => {
          if (controller.signal.aborted) return;
          // A refused term (400) just finds nothing.
          const nothing = e instanceof ApiProblem && e.code === ProblemCodes.validation;
          setAnswer({ ...asked, items: [], error: nothing ? undefined : e });
        },
      );
    return () => controller.abort();
  }, [term, by]);

  /**
   * Opens the vehicle with the record number typed, once the user asks: it is chosen when there is one. One lookup at a
   * time (Enter held or pressed twice sends one), and an answer for a number or mode the user has since changed is
   * dropped. The answer is put in the cache as the vehicle's read, so the dialog's plate list does not open it again
   * (a second audited view).
   */
  const findByNumber = async () => {
    if (findingNow.current) return;
    const n = text.trim();
    setNumberProblem(undefined);
    if (!/^\d{1,15}$/.test(n)) {
      setNumberError('Enter the record number in digits.');
      return;
    }
    setNumberError(undefined);
    setFinding(true);
    findingNow.current = true;
    const asked = ++lookup.current;
    try {
      const v = await vehicleByNumber(Number(n));
      if (asked !== lookup.current) return;
      queryClient.setQueryData(vehicleKeys.detail(v.id), v);
      onChoose({
        id: v.id,
        recordNumber: v.recordNumber,
        title: vehicleTitle(v),
        plate: v.plates.find((p) => p.isCurrent && !p.isRemoved)?.number,
        isIdentified: v.isIdentified,
        described: describedOf(v),
      });
      setText('');
    } catch (e) {
      if (asked !== lookup.current) return;
      if (e instanceof ApiProblem && e.code === ProblemCodes.notFound)
        setNumberError(`No vehicle No. ${n} that you can open.`);
      else setNumberProblem(e);
    } finally {
      findingNow.current = false;
      setFinding(false);
    }
  };

  const current = text.trim();
  const answered = answer && answer.for === current && answer.by === by ? answer : undefined;
  const items = searchable(current) ? (answered?.items ?? []) : [];
  const loading = searchable(current) && answered === undefined;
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
            lookup.current += 1;
            setNumberError(undefined);
            setNumberProblem(undefined);
          }}
        />
        {by === 'number' ? (
          <div className={styles.stack}>
            <TextField
              id={id}
              label="Record number"
              {...typedInDigits}
              isRequired={isRequired}
              autoComplete="off"
              maxLength={15}
              value={text}
              onChange={(v) => {
                lookup.current += 1;
                setText(v);
                setNumberError(undefined);
              }}
              help="The vehicle’s record number. Press Find (or Enter) to open it."
              error={numberError ?? error}
              // Enter finds the number here; it must not send the dialog's form.
              onKeyDown={(e) => {
                if (e.key === 'Enter') {
                  e.preventDefault();
                  void findByNumber();
                } else e.continuePropagation();
              }}
            />
            <div>
              <Button isDisabled={finding} onPress={() => void findByNumber()}>
                <Search aria-hidden="true" />
                Find
              </Button>
            </div>
          </div>
        ) : (
          <SearchComboBox<ChosenVehicle>
            id={id}
            label="Vehicle in the index"
            autoCapitalize="characters"
            isRequired={isRequired}
            description={
              by === 'plate'
                ? 'At least 4 letters and digits of the plate.'
                : 'The whole VIN, or its last 6 to 8 characters.'
            }
            help={by === 'plate' ? '? for one unknown character, * for any run.' : undefined}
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
            minLength={4}
          />
        )}
      </div>
      {numberProblem !== undefined && <ProblemMessage error={numberProblem} action="Could not find the vehicle" />}
      {answered?.error !== undefined && (
        <ProblemMessage error={answered.error} action="Could not search the vehicles" />
      )}
      {!canAdd ? null : onTypeNew ? (
        <p className={styles.muted}>
          Not in the index?{' '}
          <Button
            variant="quiet"
            onPress={() => {
              // A pattern (`?`, `*`) finds a plate and is none.
              const typed = /[?*]/.test(current) ? '' : current;
              onTypeNew(by === 'plate' ? { plateNumber: typed } : by === 'vin' ? { vin: typed } : {});
            }}
          >
            Enter it as a new vehicle
          </Button>
        </p>
      ) : (
        <p className={styles.muted}>
          Not in the index yet?{' '}
          <a href="/app/vehicles/new" target="_blank" rel="noreferrer">
            Add a new vehicle
            <ExternalLink aria-hidden="true" width="0.9em" height="0.9em" />
            <span className="sr-only"> (opens in a new tab)</span>
          </a>
          , then find it here.
        </p>
      )}
    </div>
  );
}
