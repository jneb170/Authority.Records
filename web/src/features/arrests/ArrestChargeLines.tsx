// The charges on an arrest, on the arrest's page and on the new-arrest form (post-MVP item 5, PR 2): in the arrest's own
// order, each with its counts, its offense date when it is not the arrest's, and the family violence answer. The list is
// the caller's (chargeLines.ts) and goes with its Save. What a line says of its charge comes from the server's catalog,
// never a state's code list of our own. Shown only to a user who may read charges.
// Each button that replaces itself moves the focus to what it acted on, and a polite status says what changed.
import { useState } from 'react';
import { ArrowDown, ArrowUp, CopyPlus, Trash2, Undo2 } from 'lucide-react';
import { useChargesInEffect } from '../../api/useChargesInEffect';
import { Button } from '../../components/Button';
import { ChargePicker, chargeSummary } from '../../components/ChargePicker';
import { yesNo } from '../../components/ChoiceField';
import { SelectField, TextField } from '../../components/fields';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { fieldId } from '../../components/form';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  addAgain,
  addCharge,
  changeLine,
  lineFieldName,
  moveLine,
  placeOf,
  removeLine,
  undoRemove,
  type ChargeLine,
  type LineError,
  type LineField,
} from './chargeLines';
import { useAnnouncement } from './useAnnouncement';
import { formatWallDate } from './wallClock';
import styles from './arrests.module.css';

export interface ArrestChargeLinesProps {
  /** The form's id, which the ids here begin with. */
  formId: string;
  lines: ChargeLine[];
  /** The saved lines the ones on screen were changed from; none for a new arrest. */
  base?: ChargeLine[];
  editing: boolean;
  onChange?: (lines: ChargeLine[]) => void;
  /** The arrest date (yyyy-mm-dd, as typed): a charge must be in force on its offense date, or on this. */
  arrestedOn: string | undefined;
  errors?: LineError[];
  /** Each saved line's own tracking numbers, by line id, and what the state calls one: a line taken off takes them with it. */
  numbers?: { label: string; byLine: ReadonlyMap<string, readonly string[]> } | null | undefined;
  time?: { zone: string; clock: string };
  /** The saved charges are still being read, or could not be: they cannot be changed until they are. */
  isPending?: boolean;
  error?: unknown;
  /** Typing here is the user's input: it renews the lock. */
  onActivity?: () => void;
}

const plural = (n: string) => `${n} ${n === '1' ? 'count' : 'counts'}`;

export function ArrestChargeLines({
  formId,
  lines,
  base,
  editing,
  onChange = () => {},
  arrestedOn,
  errors = [],
  numbers,
  time,
  isPending = false,
  error,
  onActivity,
}: ArrestChargeLinesProps) {
  const [announcement, say] = useAnnouncement();
  const [offenseDate, setOffenseDate] = useState('');
  const headingId = `${formId}-sec-charges`;
  const searchId = `${formId}-charge-search`;
  const idOf = (key: string, field: LineField) => fieldId(formId, lineFieldName(key, field));
  const buttonId = (key: string, what: 'up' | 'down') => `${idOf(key, 'charge')}-${what}`;
  const isNew = base === undefined;
  const staying = lines.filter((l) => !l.removed);
  // The server's answer for the lines with no date of their own; a line with one asks for its own date (ChargeRow).
  const effect = useChargesInEffect(
    arrestedOn,
    lines.filter((l) => !l.offenseDate).map((l) => l.charge.id),
  );
  const focus = (id: string) =>
    focusWhenPresent(() => document.getElementById(id) ?? document.getElementById(searchId));

  const move = (line: ChargeLine, by: -1 | 1) => {
    const next = moveLine(lines, line.key, by);
    const place = placeOf(next, line.key) ?? 0;
    onChange(next);
    say(`${line.charge.offenseName} is now charge ${place} of ${staying.length}.`);
    // At the end of the list the button pressed can do no more: the focus goes to the other one.
    const last = by < 0 ? place === 1 : place === staying.length;
    focusWhenPresent(() => document.getElementById(buttonId(line.key, by < 0 !== last ? 'up' : 'down')));
  };

  return (
    <section className={styles.card} aria-labelledby={headingId}>
      <h2 id={headingId} className={styles.cardTitle}>
        Charges
      </h2>
      {/* When the charges cannot be read, what is staged is still listed: it is sent with the save. */}
      {error !== undefined && error !== null && <ProblemMessage error={error} action="Could not load the charges" />}
      {isPending && lines.length === 0 ? (
        <p aria-busy="true">Loading the charges…</p>
      ) : lines.length === 0 ? (
        !error && <p className={styles.muted}>{isNew ? 'No charges yet.' : 'No charges linked.'}</p>
      ) : (
        <>
          {effect.checkFailed && <p className={styles.muted}>Could not check the charges against the arrest date.</p>}
          <ul className={styles.rows} aria-label={isNew ? 'Charges the arrest will have' : 'Charges on this arrest'}>
            {lines.map((line) => {
              const saved = base?.find((b) => b.key === line.key);
              const place = placeOf(lines, line.key);
              const named = `${line.charge.offenseName}, charge ${place}`;
              const own = (line.lineId && numbers?.byLine.get(line.lineId)) || [];
              const errorOf = (field: LineField) =>
                errors.find((e) => e.key === line.key && e.field === field)?.message;
              const change = (what: Parameters<typeof changeLine>[2]) => onChange(changeLine(lines, line.key, what));
              return (
                <li
                  key={line.key}
                  id={idOf(line.key, 'charge')}
                  tabIndex={-1}
                  className={line.removed || !line.charge.isActive ? styles.inactive : undefined}
                >
                  <span className={styles.rowTitle}>
                    {line.removed ? <del>{line.charge.offenseName}</del> : line.charge.offenseName}
                    {!isNew && !saved && <span className={styles.tag}>To be added on save</span>}
                    {line.removed && <span className={styles.tag}>To be removed on save</span>}
                    {saved && !line.removed && !sameAnswers(saved, line) && (
                      <span className={styles.tag}>Changed, not saved</span>
                    )}
                    {!line.charge.isActive && <span className={styles.tag}>Inactive</span>}
                    {line.charge.isCitationEligible && <span className={styles.tag}>Citation eligible</span>}
                  </span>
                  <span className={styles.rowMeta}>
                    {chargeSummary({
                      ...line.charge,
                      statuteCitation: line.charge.statuteLabel || line.charge.statuteCitation,
                    }) || '—'}
                  </span>
                  {(!editing || line.removed) && (
                    <span>
                      {[
                        plural(line.counts.trim()),
                        line.offenseDate && `Offense date ${formatWallDate(line.offenseDate)}`,
                        line.familyViolence === 'yes' && 'Family violence',
                        line.familyViolence === 'no' && 'Not family violence',
                      ]
                        .filter(Boolean)
                        .join(' · ')}
                    </span>
                  )}
                  {time && line.linkedAtUtc && (
                    <span className={styles.rowMeta}>
                      Linked {formatInstant(utcInstant(line.linkedAtUtc), time.zone, time.clock)}
                    </span>
                  )}
                  {!line.removed && (
                    <NotInEffect
                      line={line}
                      arrestedOn={arrestedOn}
                      onArrestDate={line.offenseDate ? undefined : effect.inEffect(line.charge.id)}
                    />
                  )}
                  {own.length > 0 && (editing || line.removed) && (
                    <Numbers line={line} own={own} label={numbers?.label ?? ''} />
                  )}
                  {errorOf('charge') && <span className={styles.lineError}>{errorOf('charge')}</span>}
                  {editing && !line.removed && (
                    <div className={styles.lineFields} role="group" aria-label={named} onInputCapture={onActivity}>
                      <TextField
                        id={idOf(line.key, 'counts')}
                        label="Counts"
                        inputMode="numeric"
                        maxLength={2}
                        value={line.counts}
                        onChange={(counts) => change({ counts })}
                        error={errorOf('counts')}
                      />
                      <TextField
                        id={idOf(line.key, 'offenseDate')}
                        label="Offense date"
                        type="date"
                        value={line.offenseDate}
                        onChange={(date) => change({ offenseDate: date })}
                        description="If not the arrest date."
                        error={errorOf('offenseDate')}
                      />
                      <SelectField
                        label="Family violence"
                        options={[{ id: '', label: 'Not answered' }, ...yesNo]}
                        selectedKey={line.familyViolence}
                        placeholder="Not answered"
                        onSelectionChange={(familyViolence) => {
                          onActivity?.();
                          change({ familyViolence });
                        }}
                      />
                    </div>
                  )}
                  {editing && (
                    <span className={styles.linkRow}>
                      {line.removed ? (
                        <Button
                          variant="quiet"
                          onPress={() => {
                            onChange(undoRemove(lines, line.key));
                            say(`${line.charge.offenseName} stays.`);
                            focus(idOf(line.key, 'charge'));
                          }}
                        >
                          <Undo2 aria-hidden="true" />
                          Undo removal of {line.charge.offenseName}
                        </Button>
                      ) : (
                        <>
                          {staying.length > 1 && (
                            <>
                              <Button
                                id={buttonId(line.key, 'up')}
                                variant="quiet"
                                aria-label={`Move up ${named}`}
                                isDisabled={place === 1}
                                onPress={() => move(line, -1)}
                              >
                                <ArrowUp aria-hidden="true" />
                                Move up
                              </Button>
                              <Button
                                id={buttonId(line.key, 'down')}
                                variant="quiet"
                                aria-label={`Move down ${named}`}
                                isDisabled={place === staying.length}
                                onPress={() => move(line, 1)}
                              >
                                <ArrowDown aria-hidden="true" />
                                Move down
                              </Button>
                            </>
                          )}
                          <Button
                            variant="quiet"
                            aria-label={`Add again ${named}, for another offense date`}
                            onPress={() => {
                              const next = addAgain(lines, line.key);
                              onChange(next.lines);
                              say(`${line.charge.offenseName} is added again. Enter its offense date.`);
                              focus(idOf(next.key, 'offenseDate'));
                            }}
                          >
                            <CopyPlus aria-hidden="true" />
                            Add again
                          </Button>
                          <Button
                            variant="quiet"
                            aria-label={`Remove ${named}`}
                            onPress={() => {
                              onChange(removeLine(lines, line.key));
                              say(
                                line.lineId
                                  ? `${line.charge.offenseName} will be removed on save.${own.length > 0 ? ` ${goes(own)}` : ''}`
                                  : `${line.charge.offenseName} will not be added.`,
                              );
                              focus(line.lineId ? idOf(line.key, 'charge') : searchId);
                            }}
                          >
                            <Trash2 aria-hidden="true" />
                            Remove
                          </Button>
                        </>
                      )}
                    </span>
                  )}
                </li>
              );
            })}
          </ul>
        </>
      )}
      <p role="status" className="sr-only">
        {announcement}
      </p>
      {editing && !isPending && !error && (
        // Typing here renews the lock, as on the lines.
        <div className={styles.addCharge} onInputCapture={onActivity}>
          <ChargePicker
            id={searchId}
            label="Add a charge"
            effectiveOn={offenseDate || arrestedOn}
            isChosen={(id) => staying.some((l) => l.charge.id === id)}
            onChoose={(charge) => {
              const next = addCharge(lines, charge, offenseDate);
              onChange(next.lines);
              if (next.did === 'already') {
                say(
                  `${charge.offenseName} is already on the arrest with that offense date. Give it more counts there.`,
                );
                focus(idOf(next.key, 'counts'));
              } else
                say(
                  next.did === 'kept'
                    ? `${charge.offenseName} stays.`
                    : `${charge.offenseName} will be added${isNew ? '' : ' on save'}.`,
                );
            }}
          />
          <TextField
            id={`${formId}-charge-date`}
            label="Offense date of the charge to add"
            type="date"
            value={offenseDate}
            onChange={setOffenseDate}
            description="If not the arrest date."
            help="The search then lists the charges in effect that day."
          />
        </div>
      )}
      {editing && !isNew && (
        <p className={styles.asideNote}>Charges are changed with the arrest&rsquo;s Save, in the order shown.</p>
      )}
    </section>
  );
}

const sameAnswers = (a: ChargeLine, b: ChargeLine) =>
  a.counts === b.counts.trim() && a.offenseDate === b.offenseDate && a.familyViolence === b.familyViolence;

const goes = (own: readonly string[]) => `${own.join(', ')} ${own.length === 1 ? 'goes' : 'go'} with this charge.`;

/** The line's own tracking numbers, and what a change does to them: the report's save does not stop for them. */
function Numbers({ line, own, label }: { line: ChargeLine; own: readonly string[]; label: string }) {
  const counts = Number(line.counts);
  return (
    <span className={styles.rowMeta}>
      {line.removed ? (
        <strong>{goes(own)}</strong>
      ) : (
        <>
          {label} {own.join(', ')}
          {counts >= 1 && counts < own.length && (
            <strong>
              {' '}
              That is {own.length} for {plural(String(counts))}: take one out under the booking and tracking numbers.
            </strong>
          )}
        </>
      )}
    </span>
  );
}

/** The save checks a new line's charge; a line already there is warned about, not stopped. */
function NotInEffect({
  line,
  arrestedOn,
  onArrestDate,
}: {
  line: ChargeLine;
  arrestedOn: string | undefined;
  onArrestDate: boolean | undefined;
}) {
  const onItsDate = useChargesInEffect(line.offenseDate || undefined, line.offenseDate ? [line.charge.id] : []);
  const on = line.offenseDate || arrestedOn;
  const inEffect = line.offenseDate ? onItsDate.inEffect(line.charge.id) : onArrestDate;
  if (inEffect !== false || !on) return null;
  return <span className={styles.rowMeta}>Not in effect on {formatWallDate(on)}. Check the charge.</span>;
}
