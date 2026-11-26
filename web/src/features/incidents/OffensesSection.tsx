// The report's offenses: the linked charges and the ones staged on screen, and the charge picker to add more
// (RecordChargesSection and ChargeSearchModal on the Blazor page). What a row shows comes from the server's charge
// catalogue; the screen holds no state's code list of its own (Documents/specs/web-incidents.md, "Charge picker").
import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Trash2, Undo2 } from 'lucide-react';
import { Button } from '../../components/Button';
import { SearchComboBox } from '../../components/SearchComboBox';
import { chargeSearchQuery, type Charge, type RecordCharge } from './api';
import { inEffectOn, isOnReport, offenseRows, type OffenseRow, type StagedCharges } from './offenses';
import { useDebounced } from './useDebounced';
import styles from './incidents.module.css';

export interface OffensesSectionProps {
  /** Charges already linked to the report (none on create). Undefined while they load. */
  linked: readonly RecordCharge[] | undefined;
  staged: StagedCharges;
  onAdd: (charge: Charge) => void;
  onRemove: (chargeId: string) => void;
  onUndoRemove: (chargeId: string) => void;
  isEditing: boolean;
  /** charge.read: the catalogue search's permission. */
  canSearch: boolean;
  /** The occurred-on date (yyyy-mm-dd, in the report's zone), for the search's effectiveOn and the warning. */
  occurredOnDate: string | undefined;
  /** The picker input's id, for links to it. */
  pickerId: string;
}

/** "Felony 2 · PC 22.02 · DPS 13150008 · NIBRS 13A Aggravated Assault", as ChargeSummary.razor joins it. */
export function chargeSummary(
  c: Partial<Pick<OffenseRow, 'levelLabel' | 'statuteCitation' | 'dpsOffenseCode' | 'nibrsLabel'>>,
) {
  return [
    c.levelLabel,
    c.statuteCitation,
    c.dpsOffenseCode ? `DPS ${c.dpsOffenseCode}` : undefined,
    c.nibrsLabel ? `NIBRS ${c.nibrsLabel}` : undefined,
  ]
    .filter(Boolean)
    .join(' · ');
}

export function OffensesSection({
  linked,
  staged,
  onAdd,
  onRemove,
  onUndoRemove,
  isEditing,
  canSearch,
  occurredOnDate,
  pickerId,
}: OffensesSectionProps) {
  const [text, setText] = useState('');
  const term = useDebounced(text.trim());
  const search = useQuery({ ...chargeSearchQuery(term, occurredOnDate), enabled: canSearch && term.length >= 2 });
  // Only results for what is typed now: an earlier term's answer is never listed, so Enter cannot choose it.
  const results = term.length >= 2 && term === text.trim() && !search.isPlaceholderData ? (search.data ?? []) : [];
  const rows = offenseRows(linked ?? [], staged);

  return (
    <>
      {linked === undefined ? (
        <p aria-busy="true" className={styles.muted}>
          Loading the offenses…
        </p>
      ) : rows.length === 0 ? (
        <p className={styles.muted}>No offenses on this report yet.</p>
      ) : (
        <ul className={styles.offenseList} aria-label="Offenses">
          {rows.map((row) => {
            const effective = inEffectOn(row, occurredOnDate);
            return (
              <li key={row.chargeId} className={row.state === 'removing' ? styles.removing : undefined}>
                <div className={styles.grow}>
                  <p className={styles.offenseName}>
                    {row.offenseName}
                    {row.state === 'adding' && <span className={styles.tag}>To be added</span>}
                    {row.state === 'removing' && <span className={styles.tag}>To be removed</span>}
                    {!row.isActive && <span className={styles.tag}>Retired</span>}
                  </p>
                  <p className={styles.offenseSub}>{chargeSummary(row)}</p>
                  {effective === false && (
                    <p className={styles.fieldWarning}>Not in effect on the occurred-on date. Check the charge.</p>
                  )}
                </div>
                {isEditing &&
                  (row.state === 'removing' ? (
                    <Button variant="quiet" onPress={() => onUndoRemove(row.chargeId)}>
                      <Undo2 aria-hidden="true" />
                      Keep <span className="sr-only">{row.offenseName}</span>
                    </Button>
                  ) : (
                    <Button variant="quiet" onPress={() => onRemove(row.chargeId)}>
                      <Trash2 aria-hidden="true" />
                      Remove <span className="sr-only">{row.offenseName}</span>
                    </Button>
                  ))}
              </li>
            );
          })}
        </ul>
      )}
      {isEditing && canSearch && (
        <SearchComboBox<Charge>
          id={pickerId}
          label="Add an offense"
          description={
            search.isError
              ? 'Could not search the charges. Try again.'
              : occurredOnDate
                ? `Words, a statute or a code. Charges in effect on ${occurredOnDate}.`
                : 'Words, a statute or a code. Enter the occurred-on time to see the charges in effect then.'
          }
          inputValue={text}
          onInputChange={setText}
          items={results}
          isLoading={search.isFetching || term !== text.trim()}
          emptyText={search.isError ? 'Could not search the charges. Try again.' : 'No charge matches.'}
          getKey={(c) => c.id}
          textValue={(c) =>
            `${c.offenseName}, ${chargeSummary(c)}${isOnReport(c.id, linked ?? [], staged) ? ', already on the report' : ''}`
          }
          renderItem={(c) => (
            <span className={styles.option}>
              <span>
                {c.offenseName}
                {isOnReport(c.id, linked ?? [], staged) && <span className={styles.tag}>On the report</span>}
              </span>
              <span className={styles.optionSub}>{chargeSummary(c)}</span>
            </span>
          )}
          onChoose={(c) => {
            onAdd(c);
            setText('');
          }}
        />
      )}
    </>
  );
}
