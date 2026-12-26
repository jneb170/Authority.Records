// The areas of a version, as people count them: each one a button that marks it in the drawing. The list is also what the drawing says, in words.
import { useState } from 'react';
import { ToggleButton } from 'react-aria-components';
import { areaText } from '../../api/areaText';
import { Button } from '../../components/Button';
import { TextField } from '../../components/fields';
import type { Area } from './api';
import { byCode, count } from './versions';
import styles from './geofile.module.css';

/** How many are listed before "Show all": a city's census tracts are hundreds. */
const first = 40;
/** From this many on, a box finds one. */
const manyAreas = 15;

export function AreaList({
  areas,
  label,
  parentLabel,
  chosen,
  onChoose,
}: {
  areas: readonly Area[];
  /** What one of them is called: "Beat". */
  label: string;
  /** What the areas above them are called: "District"; undefined where the layer is within none. */
  parentLabel: string | undefined;
  chosen: string | undefined;
  /** Undefined where there is no drawing to mark one in: the areas of an address table. */
  onChoose: ((code: string | undefined) => void) | undefined;
}) {
  const [find, setFind] = useState('');
  const [showsAll, setShowsAll] = useState(false);
  const wanted = find.trim().toLowerCase();
  const found = byCode(areas).filter((a) => !wanted || `${a.code} ${a.name}`.toLowerCase().includes(wanted));
  const listed = showsAll ? found : found.slice(0, first);
  const words = (a: Area) => (
    <>
      <span className={styles.areaName}>{areaText(a.code, a.name, label)}</span>
      {(a.parentCode || a.addressRanges > 0) && (
        <span className={styles.areaMore}>
          {[
            a.parentCode && `${parentLabel ?? 'In'} ${a.parentCode}`,
            a.addressRanges > 0 && count(a.addressRanges, 'address range'),
          ]
            .filter(Boolean)
            .join(' · ')}
        </span>
      )}
    </>
  );
  return (
    <div className={styles.areas}>
      {areas.length > manyAreas && (
        <TextField label="Find an area" type="search" value={find} onChange={setFind} maxLength={100} />
      )}
      <ul aria-label="Areas">
        {listed.map((a) => (
          <li key={a.code}>
            {onChoose ? (
              <ToggleButton
                className={styles.areaButton}
                isSelected={a.code === chosen}
                onChange={(on) => onChoose(on ? a.code : undefined)}
              >
                {words(a)}
              </ToggleButton>
            ) : (
              <div className={styles.areaRow}>{words(a)}</div>
            )}
          </li>
        ))}
      </ul>
      {found.length === 0 && <p className={styles.note}>No area has that code or name.</p>}
      {found.length > listed.length && (
        <Button variant="quiet" onPress={() => setShowsAll(true)}>
          Show all {found.length.toLocaleString('en-US')}
        </Button>
      )}
    </div>
  );
}
