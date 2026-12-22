// How one of our fields is made from theirs: a change of the fixed list (D37) and its settings. The list a field offers is the
// server's (`changes`). Nothing is saved here: the line goes back to the field mapper, which saves the draft whole.
import { useState } from 'react';
import { Plus, X } from 'lucide-react';
import { Button } from '../../components/Button';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { Form } from '../../components/form';
import { FormDialog } from '../../components/FormDialog';
import { StatusMessage } from '../../components/StatusMessage';
import { commonZones, zoneLabel } from '../../time/zoneLabels';
import type { ChangeKind, DatePattern, LetterCase, MappingLine, OurField, UnitConversion } from './mappingApi';
import {
  caseLabels,
  changeLabels,
  clean,
  conversionLabels,
  firstLine,
  kindText,
  limits,
  lineProblem,
  patternLabels,
  reads,
} from './matching';
import { TheirField, type Theirs } from './TheirField';
import styles from './matching.module.css';

const optionsOf = <K extends string>(labels: Record<K, string>) =>
  (Object.keys(labels) as K[]).map((id) => ({ id, label: labels[id] }));

/** A whole number as typed; undefined for nothing or anything else, which the check then asks for. */
const typedNumber = (text: string) => (/^\d{1,6}$/.test(text.trim()) ? Number(text.trim()) : undefined);

export function ChangeDialog({
  field,
  line: initial,
  theirs,
  onUse,
  onCancel,
}: {
  field: OurField;
  line: MappingLine | undefined;
  theirs: Theirs;
  onUse: (line: MappingLine) => void;
  onCancel: () => void;
}) {
  const [line, setLine] = useState<MappingLine>(
    () => initial ?? { ...firstLine(field, '', []), change: field.changes[0] ?? 'Copy' },
  );
  // Numbers are kept as typed, so a half-typed one is not lost while the rest is chosen.
  const [numbers, setNumbers] = useState({
    part: initial?.part?.toString() ?? '1',
    start: initial?.start?.toString() ?? '1',
    length: initial?.length?.toString() ?? '',
  });
  const [byPosition, setByPosition] = useState(initial?.start != null || initial?.length != null);
  const [problem, setProblem] = useState<string>();

  const set = (change: Partial<MappingLine>) => {
    setProblem(undefined);
    setLine((l) => ({ ...l, ...change }));
  };
  const from = reads(line);
  const one = from[0] ?? '';

  const setKind = (change: ChangeKind) => {
    // A combine needs two boxes to choose in; everything else reads one field.
    const next = change === 'Combine' ? (from.length > 1 ? from : [one, '']) : one ? [one] : [];
    set({ change, from: next });
  };

  const submit = () => {
    // Enter sends the form with the box still focused, so a typed name is trimmed here too, as leaving the box does.
    const read: MappingLine = theirs ? line : { ...line, from: from.map((f) => f.trim()) };
    const made: MappingLine =
      read.change === 'Split'
        ? byPosition
          ? {
              ...read,
              separator: null,
              part: null,
              start: typedNumber(numbers.start) ?? 0,
              length: typedNumber(numbers.length) ?? 0,
            }
          : { ...read, part: typedNumber(numbers.part) ?? 0, start: null, length: null }
        : read;
    const wrong = lineProblem(field, clean(made));
    if (wrong) setProblem(wrong);
    else onUse(clean(made));
  };

  return (
    <FormDialog isOpen title={`How “${field.name}” is made`} onCancel={onCancel}>
      <Form
        id="how-made"
        label="How it is made"
        className={styles.dialogForm}
        onSubmit={(e) => {
          e.preventDefault();
          submit();
        }}
      >
        <p className={styles.note}>{kindText(field)}.</p>
        {problem && <StatusMessage kind="error" title={problem} />}
        <SelectField
          label="Change"
          options={field.changes.map((c) => ({ id: c, label: changeLabels[c] }))}
          selectedKey={line.change}
          onSelectionChange={(c) => setKind(c as ChangeKind)}
        />
        {line.change === 'Combine' ? (
          <fieldset className={styles.fieldset}>
            <legend>Their fields, in order</legend>
            {from.map((name, i) => (
              // The boxes have no identity but their place in the order, which is what is being set.
              <div key={i} className={styles.combineRow}>
                <TheirField
                  label={`Field ${i + 1}`}
                  theirs={theirs}
                  value={name}
                  onChange={(v) => set({ from: from.map((f, j) => (j === i ? v : f)) })}
                />
                {from.length > 2 && (
                  <Button
                    variant="quiet"
                    aria-label={`Remove field ${i + 1}`}
                    onPress={() => set({ from: from.filter((_, j) => j !== i) })}
                  >
                    <X aria-hidden="true" />
                  </Button>
                )}
              </div>
            ))}
            {from.length < limits.combine && (
              <Button onPress={() => set({ from: [...from, ''] })}>
                <Plus aria-hidden="true" />
                Add a field
              </Button>
            )}
          </fieldset>
        ) : (
          <TheirField
            label="Their field"
            theirs={theirs}
            value={one}
            noneLabel={line.change === 'Constant' ? 'None: always the fixed value' : undefined}
            onChange={(v) => set({ from: v ? [v] : [] })}
          />
        )}
        {line.change === 'Combine' && (
          <TextField
            label="Put between them"
            help="Leave a single space to join the words of a name or an address."
            value={line.separator ?? ' '}
            maxLength={limits.separator}
            onChange={(separator) => set({ separator })}
          />
        )}
        {line.change === 'Split' && (
          <>
            <SelectField
              label="Which part"
              options={[
                { id: 'separator', label: 'Between separators' },
                { id: 'position', label: 'By position' },
              ]}
              selectedKey={byPosition ? 'position' : 'separator'}
              onSelectionChange={(k) => {
                setProblem(undefined);
                setByPosition(k === 'position');
              }}
            />
            {byPosition ? (
              <div className={styles.pair}>
                <TextField
                  label="First character"
                  inputMode="numeric"
                  value={numbers.start}
                  onChange={(start) => setNumbers({ ...numbers, start })}
                />
                <TextField
                  label="How many characters"
                  inputMode="numeric"
                  value={numbers.length}
                  onChange={(length) => setNumbers({ ...numbers, length })}
                />
              </div>
            ) : (
              <div className={styles.pair}>
                <TextField
                  label="Separator"
                  value={line.separator ?? ''}
                  maxLength={limits.separator}
                  onChange={(separator) => set({ separator })}
                />
                <TextField
                  label="Part number"
                  inputMode="numeric"
                  value={numbers.part}
                  onChange={(part) => setNumbers({ ...numbers, part })}
                />
              </div>
            )}
          </>
        )}
        {line.change === 'DateTime' && (
          <>
            <SelectField
              label="How its dates are written"
              placeholder="Choose one"
              options={optionsOf(patternLabels)}
              {...(line.pattern && line.pattern !== 'Unspecified' ? { selectedKey: line.pattern } : {})}
              onSelectionChange={(p) => set({ pattern: p as DatePattern })}
            />
            <SelectField
              label="Time zone"
              help="Used where a time does not say its own zone. An hour that happens twice when clocks go back is read as the first."
              options={[
                { id: '', label: 'Your agency’s time zone' },
                ...[...new Set([...commonZones, ...(line.timeZoneId ? [line.timeZoneId] : [])])].map((z) => ({
                  id: z,
                  label: zoneLabel(z),
                })),
              ]}
              selectedKey={line.timeZoneId ?? ''}
              onSelectionChange={(timeZoneId) => set({ timeZoneId: timeZoneId || null })}
            />
          </>
        )}
        {line.change === 'Units' && (
          <SelectField
            label="Units"
            placeholder="Choose one"
            options={optionsOf(conversionLabels)}
            {...(line.conversion && line.conversion !== 'Unspecified' ? { selectedKey: line.conversion } : {})}
            onSelectionChange={(c) => set({ conversion: c as UnitConversion })}
          />
        )}
        {line.change === 'CaseAndSpacing' && (
          <>
            <SelectField
              label="Letters"
              options={optionsOf(caseLabels)}
              selectedKey={line.case ?? 'AsGiven'}
              onSelectionChange={(c) => set({ case: c as LetterCase })}
            />
            <CheckboxField
              label="Remove extra spaces"
              isSelected={line.collapseSpaces ?? false}
              onChange={(collapseSpaces) => set({ collapseSpaces })}
            />
            <CheckboxField
              label="Remove punctuation"
              isSelected={line.removePunctuation ?? false}
              onChange={(removePunctuation) => set({ removePunctuation })}
            />
          </>
        )}
        {line.change === 'Constant' &&
          (field.kind === 'Code' ? (
            <SelectField
              label="Fixed value"
              placeholder="Choose one"
              options={field.codes.map((c) => ({ id: c.value, label: c.label }))}
              {...(line.value ? { selectedKey: line.value } : {})}
              onSelectionChange={(value) => set({ value })}
            />
          ) : (
            <TextField
              label="Fixed value"
              value={line.value ?? ''}
              maxLength={limits.constant}
              inputMode={field.kind === 'WholeNumber' ? 'numeric' : 'text'}
              onChange={(value) => set({ value })}
            />
          ))}
        {line.change === 'Crosswalk' && (
          <p className={styles.note}>
            Each of their codes is matched to one of ours on the codes page. A message with a code nobody has answered
            is held for a person.
          </p>
        )}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button variant="primary" type="submit">
            Use this
          </Button>
        </div>
      </Form>
    </FormDialog>
  );
}
