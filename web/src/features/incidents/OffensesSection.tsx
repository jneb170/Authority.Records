// The report's offenses: the linked charges and the ones staged on screen, and the charge picker to add more
// (RecordChargesSection and ChargeSearchModal on the Blazor page). What a row shows comes from the server's charge
// catalogue; the screen holds no state's code list of its own (Documents/specs/web-incidents.md, "Charge picker").
import { useQuery } from '@tanstack/react-query';
import { Trash2, Undo2 } from 'lucide-react';
import { chargesInEffectQuery, inEffectById } from '../../api/lookups';
import { Button } from '../../components/Button';
import { ChargePicker, chargeSummary } from '../../components/ChargePicker';
import type { Charge, RecordCharge } from './api';
import { isOnReport, offenseRows, type StagedCharges } from './offenses';
import styles from './incidents.module.css';

export interface OffensesSectionProps {
  /** Charges already linked to the report (none on create). Undefined while they load. */
  linked: readonly RecordCharge[] | undefined;
  staged: StagedCharges;
  onAdd: (charge: Charge) => void;
  onRemove: (chargeId: string) => void;
  onUndoRemove: (chargeId: string) => void;
  isEditing: boolean;
  /** charge.read: the catalogue search's permission, and the in-effect read's. */
  canSearch: boolean;
  /** The occurred-on date (yyyy-mm-dd, in the report's zone), for the search's effectiveOn and the warning. */
  occurredOnDate: string | undefined;
  /** The picker input's id, for links to it. */
  pickerId: string;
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
  const rows = offenseRows(linked ?? [], staged);
  // The warning asks the server (#329): whether each charge was in effect on the occurred-on date, by the catalogue's
  // own rule. No answer (no date, no charge.read, a failed read) means no warning, never a guess from raw dates.
  const ids = rows.map((r) => r.chargeId).slice(0, 100);
  const inEffect = useQuery({
    ...chargesInEffectQuery(occurredOnDate ?? '', ids),
    enabled: canSearch && occurredOnDate !== undefined && ids.length > 0,
  });
  const effectiveById = inEffectById(inEffect.data);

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
            const effective = occurredOnDate === undefined ? undefined : effectiveById.get(row.chargeId);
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
        <ChargePicker
          id={pickerId}
          effectiveOn={occurredOnDate}
          isChosen={(chargeId) => isOnReport(chargeId, linked ?? [], staged)}
          onChoose={onAdd}
        />
      )}
    </>
  );
}
