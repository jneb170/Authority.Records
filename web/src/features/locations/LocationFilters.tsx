// The Locations list's filters (roadmap 1.12, D13): what is looked for most on one line, the rest behind "More filters", which is open
// while one of them is set. They apply on Search or Enter, not on every keystroke, so a slow connection is not flooded with requests
// and the audit log not with searches. What is typed goes in the search's body and the history entry, never the URL (listSearch.ts).
import { useState, type FormEvent } from 'react';
import { useQueries, useQuery } from '@tanstack/react-query';
import { ChevronDown, ChevronUp, Search, X } from 'lucide-react';
import { areaLayersQuery, layerAreasQuery } from '../../api/areaLayers';
import { areaKey, areaOfKey, areaOptions } from '../../api/areaText';
import { Button } from '../../components/Button';
import { SelectField, TextField } from '../../components/fields';
import { typedAsName } from '../../components/keyboardKinds';
import { LocationPicklists, picklistQuery, type LocationListParams } from './api';
import { inactiveItemLabel } from './PicklistField';
import { locationKinds } from './sections/kind';
import { pastedPair } from './sections/point';
import styles from './locations.module.css';

const mainKeys = ['q', 'city', 'zip', 'layer', 'area'] as const;
const moreKeys = ['kind', 'state', 'place', 'from', 'to', 'cross', 'near', 'within'] as const;
export const filterKeys = [...mainKeys, ...moreKeys] as const;
type FilterValues = Pick<LocationListParams, (typeof filterKeys)[number]>;
const noFilters = Object.fromEntries(filterKeys.map((k) => [k, undefined])) as FilterValues;

const isSet = (params: LocationListParams, keys: readonly (keyof FilterValues)[]) =>
  keys.some((k) => params[k] !== undefined && params[k] !== '');
export const hasFilters = (params: LocationListParams) => isSet(params, filterKeys);

/** How far from a point, in meters: the server takes 10 to 5,000. */
const distances = [
  { id: '75', label: '250 feet' },
  { id: '150', label: '500 feet' },
  { id: '305', label: '1,000 feet' },
  { id: '805', label: 'Half a mile' },
  { id: '1609', label: '1 mile' },
  { id: '4828', label: '3 miles' },
];
const defaultDistance = 305;

type Typed = Record<'q' | 'city' | 'zip' | 'place' | 'from' | 'to' | 'cross' | 'near', string>;
type FieldError = 'from' | 'to' | 'near';

export function Filters({ params, onApply }: { params: LocationListParams; onApply: (f: FilterValues) => void }) {
  const [typed, setTyped] = useState<Typed>({
    q: params.q ?? '',
    city: params.city ?? '',
    zip: params.zip ?? '',
    place: params.place ?? '',
    from: params.from?.toString() ?? '',
    to: params.to?.toString() ?? '',
    cross: params.cross ?? '',
    near: params.near ?? '',
  });
  const [kind, setKind] = useState(params.kind ?? '');
  const [state, setState] = useState(params.state ?? '');
  const [area, setArea] = useState(params.layer && params.area ? areaKey(params.layer, params.area) : '');
  const [within, setWithin] = useState(String(params.within ?? defaultDistance));
  const [errors, setErrors] = useState<Partial<Record<FieldError, string>>>({});
  const [showsMore, setShowsMore] = useState(() => isSet(params, moreKeys));

  const { data: states } = useQuery(picklistQuery(LocationPicklists.state));
  const { data: layers = [] } = useQuery(areaLayersQuery);
  const areasOfLayers = useQueries({ queries: layers.map((layer) => layerAreasQuery(layer)) });
  const areas = areaOptions(layers.map((layer, i) => ({ layer, areas: areasOfLayers[i]?.data ?? [] })));

  const text = (key: keyof Typed) => ({
    value: typed[key],
    onChange: (value: string) => {
      setTyped((t) => ({ ...t, [key]: value }));
      setErrors((e) => ({ ...e, [key]: undefined }));
    },
  });

  const submit = (event: FormEvent) => {
    event.preventDefault();
    // Blank text is no filter, and spaces around a value are no part of it (the server trims them too).
    const clean = (key: keyof Typed) => typed[key].trim() || undefined;
    const found: typeof errors = {};
    const from = clean('from');
    const to = clean('to');
    if (from && !/^\d{1,9}$/.test(from)) found.from = 'Digits only.';
    if (to && !/^\d{1,9}$/.test(to)) found.to = 'Digits only.';
    if (!found.from && !found.to && from && to && Number(to) < Number(from)) found.to = 'Below the lowest number.';
    const near = clean('near');
    const point = pastedPair(near);
    if (near && (!point || Math.abs(Number(point.latitude)) > 90 || Math.abs(Number(point.longitude)) > 180))
      found.near = 'Enter latitude and longitude, such as 33.0198, -96.6989.';
    setErrors(found);
    if (Object.keys(found).length > 0) {
      // They are all behind the button: what is wrong must be seen.
      setShowsMore(true);
      return;
    }
    onApply({
      q: clean('q'),
      city: clean('city'),
      zip: clean('zip'),
      place: clean('place'),
      cross: clean('cross'),
      from: from ? Number(from) : undefined,
      to: to ? Number(to) : undefined,
      near,
      within: near ? Number(within) : undefined,
      kind: kind || undefined,
      state: state || undefined,
      ...areaOfKey(area),
    });
  };
  // The form is drawn afresh from the list's filters (its key), so none of what was typed stays.
  const clear = () => onApply(noFilters);

  // Lengths are GetLocationsPageQueryValidator's: a longer value is a 400.
  return (
    <form role="search" aria-label="Filter locations" className={styles.filters} onSubmit={submit} noValidate>
      <TextField
        label="Address or place"
        type="search"
        placeholder="Street, number and street, or place name"
        maxLength={200}
        className={styles.filterWide}
        {...text('q')}
        {...typedAsName}
      />
      <TextField {...typedAsName} label="City" maxLength={100} {...text('city')} />
      <TextField label="ZIP" maxLength={10} inputMode="numeric" mono {...text('zip')} />
      {(layers.length > 0 || area) && (
        <SelectField
          label="Area"
          className={styles.filterWide}
          options={[
            { id: '', label: 'All areas' },
            ...areas,
            // A bookmarked area that today's boundaries do not have still filters; say so rather than show a blank.
            ...(area && !areas.some((a) => a.id === area) ? [{ id: area, label: areaOfKey(area).area ?? '' }] : []),
          ]}
          selectedKey={area}
          onSelectionChange={setArea}
        />
      )}
      {showsMore && (
        <>
          <SelectField
            label="Kind of location"
            options={[{ id: '', label: 'All kinds' }, ...locationKinds]}
            selectedKey={kind}
            onSelectionChange={setKind}
          />
          <SelectField
            label="State"
            options={[
              { id: '', label: 'All states' },
              ...(states ?? []).map((s) => ({ id: s.id, label: s.label })),
              // A bookmarked state that is not in the agency's active list still filters; say so rather than show a blank.
              ...(state && states && !states.some((s) => s.id === state)
                ? [{ id: state, label: inactiveItemLabel }]
                : []),
            ]}
            selectedKey={state}
            onSelectionChange={setState}
          />
          <TextField
            {...typedAsName}
            label="Place name"
            maxLength={200}
            help="Any of the names a place goes by."
            {...text('place')}
          />
          <TextField
            {...typedAsName}
            label="Cross street"
            maxLength={200}
            help="Finds the intersections with it."
            {...text('cross')}
          />
          <TextField
            label="Block from"
            maxLength={9}
            inputMode="numeric"
            mono
            placeholder="1400"
            help="With the street in Address or place. A number counts by the digits it starts with: 1234B is 1234, and N54W16164 is in no block."
            error={errors.from}
            {...text('from')}
          />
          <TextField
            label="Block to"
            maxLength={9}
            inputMode="numeric"
            mono
            placeholder="1499"
            error={errors.to}
            {...text('to')}
          />
          <TextField
            label="Near a point"
            maxLength={60}
            mono
            placeholder="33.0198, -96.6989"
            help="Latitude and longitude. Lists the nearest first."
            error={errors.near}
            {...text('near')}
          />
          <SelectField
            label="Within"
            options={
              distances.some((d) => d.id === within)
                ? distances
                : [...distances, { id: within, label: `${Number(within).toLocaleString()} meters` }]
            }
            selectedKey={within}
            onSelectionChange={setWithin}
          />
        </>
      )}
      <div className={styles.filterActions}>
        <Button type="submit" variant="secondary">
          <Search aria-hidden="true" />
          Search
        </Button>
        {/* What is set in there would go on filtering unseen, so it stays open until it is cleared. */}
        {!isSet(params, moreKeys) && (
          <Button variant="quiet" aria-expanded={showsMore} onPress={() => setShowsMore((shows) => !shows)}>
            {showsMore ? <ChevronUp aria-hidden="true" /> : <ChevronDown aria-hidden="true" />}
            {showsMore ? 'Fewer filters' : 'More filters'}
          </Button>
        )}
        {hasFilters(params) && (
          <Button variant="quiet" onPress={clear}>
            <X aria-hidden="true" />
            Clear
          </Button>
        )}
      </div>
    </form>
  );
}
