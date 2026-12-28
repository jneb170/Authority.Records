// Which of the agency's own areas a report counts (roadmap 1.12, D24): those of the layer chosen, each a box to tick. A layer of more areas than the
// server takes at once, or one whose areas could not be read, has its codes typed.
import { useQuery } from '@tanstack/react-query';
import { areaLayersQuery, layerAreasQuery } from '../../api/areaLayers';
import { areaText, layerLabel } from '../../api/areaText';
import { CheckboxField, TextField } from '../../components/fields';
import { entriesOf, maxAreas, textOf, type Entries } from './reportSearch';
import styles from './reports.module.css';

export function ReportAreaFilter({
  layer,
  value,
  onChange,
  error,
}: {
  layer: { id: string; name: string };
  /** The codes, ticked or typed ("11, 12"). */
  value: Entries;
  onChange: (value: Entries) => void;
  error: string | undefined;
}) {
  const { data: layers, isPending } = useQuery(areaLayersQuery);
  const inForce = layers?.find((l) => l.id === layer.id);
  const areas = useQuery(layerAreasQuery(inForce));
  if (isPending || (inForce && areas.isPending))
    return (
      <p role="status" className={styles.note}>
        Loading {layer.name}…
      </p>
    );
  if (!inForce || !areas.data || areas.data.length > maxAreas)
    return (
      <TextField
        label={`Codes of ${layer.name}`}
        help={`Separated by commas (11, 12), up to ${maxAreas}.`}
        value={textOf(value)}
        onChange={onChange}
        maxLength={500}
        error={error}
        mono
      />
    );
  const codes = entriesOf(value);
  const isChosen = (code: string) => codes.some((c) => c.toUpperCase() === code.toUpperCase());
  const label = layerLabel(inForce.kind, inForce.name, []);
  // A code the address names that the boundaries of today no longer have: the report still counts it.
  const earlier = codes.filter((c) => !areas.data.some((a) => a.code.toUpperCase() === c.toUpperCase()));
  const options = [
    ...[...areas.data]
      .sort((a, b) => a.code.localeCompare(b.code, undefined, { numeric: true }))
      .map((a) => ({ code: a.code, text: areaText(a.code, a.name, label) })),
    ...earlier.map((code) => ({ code, text: `${code} (earlier boundaries)` })),
  ];
  const errorId = `areas-error-${layer.id}`;
  return (
    <fieldset className={styles.areaChoices} aria-describedby={error ? errorId : undefined}>
      <legend>{layer.name}</legend>
      <div>
        {options.map(({ code, text }) => (
          <CheckboxField
            key={code}
            label={text}
            isSelected={isChosen(code)}
            onChange={(on) =>
              onChange(on ? [...codes, code] : codes.filter((c) => c.toUpperCase() !== code.toUpperCase()))
            }
          />
        ))}
      </div>
      {error && (
        <p id={errorId} className={styles.areaError} role="alert">
          {error}
        </p>
      )}
    </fieldset>
  );
}
