// The incident's Property Segments (NIBRS Segment 3, DE 14 to 22; roadmap 1.10N PR 7, D20), as
// IncidentNibrsPropertyPanel.razor: what the report sends, derived by the server from the incident's property items and
// each offense's answer, read-only. One entry per loss type with its descriptions (each naming the report items it
// reports), values ("fixed by the FBI" where D3 applies), recovery dates, vehicle counts and drug entries. Past three
// seized drug entries it says which two are reported first and why, and offers the choice of them (D7), saved at once.
// Without property.read the part is withheld and the panel says so, never that there is no property (D15). The
// property findings stay with the others, under "NIBRS check". Also here: an offense's answer editor (D8 to D10), which
// the offense's entry shows while the report is edited.
import { useEffect, useState } from 'react';
import { Button } from '../../../components/Button';
import { SelectField } from '../../../components/fields';
import { formatCalendarDate } from '../people';
import type { NibrsCodeLists, NibrsOffense, NibrsProperty } from './api';
import {
  drugChoiceOptions,
  drugLabel,
  drugText,
  itemsText,
  propertyAnswerOptions,
  takesDrugsNotSeized,
  valueText,
} from './property';
import styles from './nibrs.module.css';
import { Dd } from '../../../components/Value';

export interface PropertyPanelProps {
  property: NibrsProperty | null | undefined;
  lists: NibrsCodeLists;
  /** An offense on the incident uses property, so the panel says what is (not) reported even when nothing is. */
  expected: boolean;
  /** The report is edited under this user's lock and no editor is open: the drug choice may change. */
  canWrite: boolean;
  /** A change is being sent: the controls stay, disabled. */
  busy: boolean;
  /** Saves the drug types reported first, in order; empty follows the agency's order. Resolves false when refused, undefined when not sent. */
  setDrugPriority: (drugTypes: string[]) => Promise<boolean | undefined>;
  /** Whether a choice holds picks not saved, by a key per control: leaving asks first. Stable across renders. */
  onDraft?: DraftReporter;
}

/** Reports whether the control `key` holds picks not saved yet. */
export type DraftReporter = (key: string, hasInput: boolean) => void;

/** Tells `onDraft` whether the picks differ from what is stored, and that they are gone when the control goes. */
function useDraft(onDraft: DraftReporter | undefined, key: string, dirty: boolean) {
  useEffect(() => {
    onDraft?.(key, dirty);
    return () => onDraft?.(key, false);
  }, [onDraft, key, dirty]);
}

/**
 * Whether the panel has anything to say: an offense that uses property, segments reported anyway (a weapon seized on an
 * assault, D1), or the part withheld, which may hide such segments and so is always said (D15).
 */
export const showsPropertyPanel = (property: NibrsProperty | null | undefined, expected: boolean) =>
  !!property && (expected || property.withheld || (property.segments?.length ?? 0) > 0);

export function PropertyPanel({
  property,
  lists,
  expected,
  canWrite,
  busy,
  setDrugPriority,
  onDraft,
}: PropertyPanelProps) {
  if (!property || !showsPropertyPanel(property, expected)) return null;
  if (property.withheld)
    return (
      <p className={styles.muted} data-testid="nibrs-property-withheld">
        Withheld: you do not have permission to see the incident's property. The NIBRS check below says what to fix.
      </p>
    );
  const segments = property.segments ?? [];
  const priority = property.drugPriority;
  return (
    <>
      {segments.length === 0 ? (
        <p className={styles.muted}>
          No property is reported. Put the property on the report, or answer None or Unknown on the offense above.
        </p>
      ) : (
        <ul className={styles.entries}>
          {segments.map((s) => (
            <li key={s.lossType} className={styles.entry}>
              <div className={styles.entryHead}>
                <h4 className={styles.entryTitle}>{s.lossTypeLabel}</h4>
                {s.derived && <span className={styles.tag}>Derived</span>}
              </div>
              {s.derived && (
                <p className={styles.muted}>
                  Reported without being asked: every offense that uses property was attempted. Answer None or Unknown
                  on the offense to report that instead.
                </p>
              )}
              {s.descriptions.length > 0 && (
                <ul className={styles.descriptions}>
                  {s.descriptions.map((d) => (
                    <li key={d.code}>
                      <strong>{d.label}</strong>: {valueText(d)}
                      {d.dateRecovered && <>, recovered {formatCalendarDate(d.dateRecovered) ?? d.dateRecovered}</>}
                      {d.itemNumbers.length > 0 && <span className={styles.muted}> · {itemsText(d.itemNumbers)}</span>}
                    </li>
                  ))}
                </ul>
              )}
              {(s.stolenVehicles != null || s.recoveredVehicles != null || s.drugs.length > 0) && (
                <dl className={styles.facts}>
                  {s.stolenVehicles != null && (
                    <div className={styles.fact}>
                      <dt>Stolen vehicles (DE 18)</dt>
                      <Dd>{s.stolenVehicles}</Dd>
                    </div>
                  )}
                  {s.recoveredVehicles != null && (
                    <div className={styles.fact}>
                      <dt>Recovered vehicles (DE 19)</dt>
                      <Dd>{s.recoveredVehicles}</Dd>
                    </div>
                  )}
                  {s.drugs.length > 0 && (
                    <div className={styles.fact}>
                      <dt>{s.lossType === '1' ? 'Drug types not seized' : 'Drugs (DE 20 to 22)'}</dt>
                      <Dd>{s.drugs.map(drugText).join('; ')}</Dd>
                    </div>
                  )}
                </dl>
              )}
            </li>
          ))}
        </ul>
      )}

      {priority && priority.reportedFirst.length > 0 && (
        <div className={styles.block} data-testid="nibrs-drug-priority">
          <p>
            {priority.seizedEntries.length} drug entries were seized, more than the three a report holds. Reported
            first: <strong>{priority.reportedFirst.map(drugText).join(' and ')}</strong>, with X = Over 3 Drug Types,{' '}
            {priority.incidentChoice.length > 0 ? 'as chosen for this incident.' : "by the agency's drug order."}
          </p>
          <p className={styles.muted}>In order: {priority.seizedEntries.map(drugText).join('; ')}</p>
          {canWrite && (
            <DrugChoice
              key={priority.incidentChoice.join(',')}
              stored={priority.incidentChoice}
              options={drugChoiceOptions(priority, lists)}
              max={lists.property?.maxDrugPriorityChoice ?? 2}
              busy={busy}
              save={setDrugPriority}
              onDraft={onDraft}
            />
          )}
        </div>
      )}
      {priority && priority.reportedFirst.length === 0 && priority.incidentChoice.length > 0 && (
        <div className={styles.block}>
          <p className={styles.muted}>
            This incident's choice of the drug types reported first (
            {priority.incidentChoice.map((c) => drugLabel(lists, c)).join(', ')}) is kept, and applies only when more
            than three drug entries are seized.
          </p>
          {canWrite && (
            <div className={styles.actions}>
              <Button isDisabled={busy} onPress={() => void setDrugPriority([])}>
                Follow the agency's order
              </Button>
            </div>
          )}
        </div>
      )}
    </>
  );
}

/**
 * The drug types reported first (D7): "Report first", then "Then", each from the drug types seized; a later one only
 * after an earlier one, since it would otherwise be sent, and reported, first. Saved by its button; a refusal shows the
 * stored choice again.
 */
function DrugChoice({
  stored,
  options,
  max,
  busy,
  save,
  onDraft,
}: {
  stored: string[];
  options: { id: string; label: string }[];
  max: number;
  busy: boolean;
  save: (drugTypes: string[]) => Promise<boolean | undefined>;
  onDraft?: DraftReporter | undefined;
}) {
  const [choice, setChoice] = useState<string[]>(stored);
  useDraft(onDraft, 'drug-priority', choice.join(',') !== stored.join(','));
  const pick = (index: number, code: string) =>
    setChoice((c) => {
      const next = c.slice(0, index);
      if (code) next.push(code, ...c.slice(index + 1).filter((x) => x !== code));
      return next;
    });
  const send = (drugTypes: string[]) =>
    void save(drugTypes).then((ok) => {
      if (ok === false) setChoice(stored);
    });
  return (
    <div className={styles.choiceRow}>
      {Array.from({ length: max }, (_, i) => (
        <SelectField
          key={i}
          id={`nibrs-drug-priority-${i + 1}`}
          label={i === 0 ? 'Report first' : 'Then'}
          isDisabled={busy || (i > 0 && !choice[i - 1])}
          options={[
            { id: '', label: "The agency's order" },
            ...options.filter((o) => o.id === choice[i] || !choice.slice(0, i).includes(o.id)),
          ]}
          selectedKey={choice[i] ?? ''}
          onSelectionChange={(key) => pick(i, key)}
        />
      ))}
      <div className={styles.actions}>
        <Button variant="primary" isDisabled={busy} onPress={() => send(choice.filter(Boolean))}>
          Save the choice
        </Button>
        {stored.length > 0 && (
          <Button isDisabled={busy} onPress={() => send([])}>
            Follow the agency's order
          </Button>
        )}
      </div>
    </div>
  );
}

/**
 * An offense's answer (D8, D9): None or Unknown where its saved DE 7 allows it, sent by its own request at once (D16).
 * On a 35A answered None, the drug types not seized (D10), saved by their button. A refusal shows the stored values again.
 */
export function OffensePropertyEditor({
  offense,
  label,
  lists,
  busy,
  setAnswer,
  onDraft,
}: {
  offense: NibrsOffense;
  /** The offense as its entry names it: "220 Burglary/Breaking & Entering". */
  label: string;
  lists: NibrsCodeLists;
  busy: boolean;
  /** Sends the answer with the drug types not seized; resolves false when refused. */
  setAnswer: (propertyLoss: string | null, drugTypesNotSeized: string[] | null) => Promise<boolean | undefined>;
  /** Whether the drug types not seized hold picks not saved; leaving asks first. Stable across renders. */
  onDraft?: DraftReporter | undefined;
}) {
  const options = propertyAnswerOptions(offense, lists);
  const stored = offense.drugTypesNotSeized ?? [];
  if (options.length === 0) return null;
  return (
    <div className={styles.fieldGrid}>
      <SelectField
        id={`nibrs-property-loss-${offense.id}`}
        label="Property involved: answer"
        description={`For ${label}, when no report item covers it.`}
        isDisabled={busy}
        options={options}
        selectedKey={offense.propertyLoss ?? ''}
        onSelectionChange={(key) => {
          const loss = key || null;
          if (loss === (offense.propertyLoss ?? null)) return;
          // The request replaces both: None keeps the drug types stored, any other answer clears them.
          void setAnswer(loss, loss === '1' && stored.length > 0 ? stored : null);
        }}
      />
      {takesDrugsNotSeized(offense, lists) && (
        <DrugsNotSeized
          key={stored.join(',')}
          offenseId={offense.id}
          stored={stored}
          lists={lists}
          busy={busy}
          save={(drugs) => setAnswer('1', drugs)}
          onDraft={onDraft}
        />
      )}
    </div>
  );
}

/** Up to three DE 20 codes a 35A answered None did not seize (D10); the server refuses what the FBI would. */
function DrugsNotSeized({
  offenseId,
  stored,
  lists,
  busy,
  save,
  onDraft,
}: {
  offenseId: string;
  stored: string[];
  lists: NibrsCodeLists;
  busy: boolean;
  save: (drugs: string[]) => Promise<boolean | undefined>;
  onDraft?: DraftReporter | undefined;
}) {
  const [slots, setSlots] = useState<string[]>(stored);
  useDraft(onDraft, `not-seized-${offenseId}`, slots.filter(Boolean).join(',') !== stored.join(','));
  const property = lists.property;
  if (!property) return null;
  const max = property.maxDrugTypesNotSeized;
  return (
    <fieldset className={styles.fieldset}>
      <legend>Drug types not seized (DE 20, up to {max})</legend>
      {Array.from({ length: max }, (_, i) => (
        <SelectField
          key={i}
          id={`nibrs-not-seized-${offenseId}-${i + 1}`}
          label={`Drug type not seized ${i + 1}`}
          isDisabled={busy}
          options={[
            { id: '', label: 'Not set' },
            ...property.drugType.codes.map((c) => ({ id: c.code, label: `${c.code} = ${c.meaning}` })),
          ]}
          selectedKey={slots[i] ?? ''}
          onSelectionChange={(key) =>
            setSlots((s) => {
              const next = Array.from({ length: max }, (_, j) => s[j] ?? '');
              next[i] = key;
              return next;
            })
          }
        />
      ))}
      <div className={styles.actions}>
        <Button
          isDisabled={busy}
          onPress={() =>
            void save(slots.filter(Boolean)).then((ok) => {
              if (ok === false) setSlots(stored);
            })
          }
        >
          Save the drug types
        </Button>
      </div>
    </fieldset>
  );
}
