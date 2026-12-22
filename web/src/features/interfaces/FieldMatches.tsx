// The field mapper's table (roadmap 1G.0 PR 7): a row for each of our fields, with the field of theirs it is made from, how,
// and what the sample holds there. A list of labelled controls rather than a grid, so Tab goes through every drop-down in
// order. Read-only for a version that is not a draft, or a reader who may not change it.
import { Pencil } from 'lucide-react';
import { Button } from '../../components/Button';
import type { MappingLine, OurField } from './mappingApi';
import { describeChange, kindText, lineProblem, readFrom, reads, type Lines } from './matching';
import { examplesOf, isInSample, TheirField, type Theirs } from './TheirField';
import styles from './matching.module.css';

export const rowId = (key: string) => `match-${key}`;

export function FieldMatches({
  fields,
  lines,
  theirs,
  canEdit,
  isBusy,
  isChecked,
  onChange,
  onHow,
}: {
  fields: readonly OurField[];
  lines: Lines;
  theirs: Theirs;
  canEdit: boolean;
  /** A save is on its way: its answer replaces the lines, so nothing is changed meanwhile. */
  isBusy: boolean;
  /** A save was tried: what a line lacks is shown as an error, not only as a note. */
  isChecked: boolean;
  onChange: (field: OurField, line: MappingLine | undefined) => void;
  onHow: (field: OurField) => void;
}) {
  return (
    <ul className={styles.rows} aria-label="Our fields and what makes each">
      {fields.map((field) => {
        const line = lines.get(field.key);
        const from = line ? reads(line).filter(Boolean) : [];
        const examples = examplesOf(theirs, from).slice(0, 3);
        const problem = canEdit && line ? lineProblem(field, line) : undefined;
        const isSimple = !line || (line.change !== 'Combine' && line.change !== 'Constant');
        const needs = field.requiredWith && fields.find((f) => f.key === field.requiredWith);
        return (
          <li key={field.key} className={styles.row}>
            <div className={styles.ours}>
              <h3>{field.name}</h3>
              <p>
                {field.required && <strong>Required. </strong>}
                {needs && `Required with “${needs.name}”. `}
                {kindText(field)}
              </p>
            </div>
            <div className={styles.theirs}>
              {canEdit && isSimple ? (
                <TheirField
                  id={rowId(field.key)}
                  label={`Their field for “${field.name}”`}
                  theirs={theirs}
                  value={from[0] ?? ''}
                  noneLabel="Not matched"
                  isDisabled={isBusy}
                  onChange={(name) => {
                    if (name) onChange(field, readFrom(field, line, name, examplesOf(theirs, [name])));
                    // A name being typed again is empty for a moment: the line keeps its change until the box is left empty.
                    else onChange(field, line && !theirs ? { ...line, from: [] } : undefined);
                  }}
                  onLeftEmpty={() => line && onChange(field, undefined)}
                />
              ) : (
                <p>
                  <span className={styles.smallLabel}>Their field</span>
                  {from.length ? from.join(' + ') : line ? 'None' : 'Not matched'}
                </p>
              )}
            </div>
            <div className={styles.how}>
              {line && (
                <p>
                  <span className={styles.smallLabel}>How</span>
                  {describeChange(field, line)}
                </p>
              )}
              {examples.length > 0 && (
                <p className={styles.examples}>
                  <span className={styles.smallLabel}>In the sample</span>
                  {examples.join(' · ')}
                </p>
              )}
              {canEdit && from.some((f) => !isInSample(theirs, f)) && (
                <p className={styles.warning}>The sample has no such field.</p>
              )}
              {problem && (
                <p className={isChecked ? styles.error : styles.warning} role={isChecked ? 'alert' : undefined}>
                  {problem}
                </p>
              )}
              {canEdit && (
                <div className={styles.actions}>
                  <Button
                    id={isSimple ? undefined : rowId(field.key)}
                    variant="quiet"
                    isDisabled={isBusy}
                    aria-label={`${line ? 'Change how' : 'Make it another way'}: ${field.name}`}
                    onPress={() => onHow(field)}
                  >
                    <Pencil aria-hidden="true" />
                    {line ? 'Change how' : 'Make it another way'}
                  </Button>
                  {!isSimple && (
                    <Button
                      variant="quiet"
                      isDisabled={isBusy}
                      aria-label={`Take it off: ${field.name}`}
                      onPress={() => onChange(field, undefined)}
                    >
                      Take it off
                    </Button>
                  )}
                </div>
              )}
            </div>
          </li>
        );
      })}
    </ul>
  );
}
