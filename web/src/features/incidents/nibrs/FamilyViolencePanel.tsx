// The Texas family violence indicator (DPS Segment 8, T2; roadmap 1.2 PR 7b), as the classic TexasFamilyViolencePanel:
// shown only to a Texas agency and only when the incident reports Segment 8 (a crime against a person or a robbery, or
// an override set). It says the value reported and why; while the report is edited, the override is chosen here, each
// choice saved at once. "As the relationships say" clears the override, so the derived value is reported again.
import { useState } from 'react';
import { SelectField } from '../../../components/fields';
import type { FamilyViolenceIndicator } from './api';
import { SaveProblem } from './NibrsFields';
import { useHold, type HoldReporter } from './NibrsPart';
import { familyViolenceDerivedLabel, familyViolenceValue } from './texas';
import styles from './nibrs.module.css';
import incidentStyles from '../incidents.module.css';
import { Dd } from '../../../components/Value';

export function FamilyViolencePanel({
  indicator,
  canWrite,
  isDisabled,
  setOverride,
  onHold,
}: {
  indicator: FamilyViolenceIndicator;
  /** The report is edited under this user's lock and the NIBRS segments may change. */
  canWrite: boolean;
  /** Another change is being sent, or another editor of the section is open. */
  isDisabled: boolean;
  /** Sends the override; rejects when refused (a lock refusal is the banner's, so the caller says which to show). */
  setOverride: (value: boolean | null) => Promise<void>;
  /** Whether the panel holds a refusal: the section then stays open. */
  onHold?: HoldReporter;
}) {
  const [problem, setProblem] = useState<unknown>();
  // A refusal that is not drawn holds nothing: the panel is empty once the indicator no longer applies.
  useHold(onHold, 'family-violence', indicator.applies && problem !== undefined);
  if (!indicator.applies) return null;
  const effective = indicator.effective;
  return (
    <section className={styles.block} aria-labelledby="nibrs-family-violence">
      <h3
        id="nibrs-family-violence"
        tabIndex={-1}
        className={[styles.blockTitle, incidentStyles.anchorTarget].join(' ')}
      >
        Family violence (Texas)
      </h3>
      <dl className={styles.facts}>
        <div className={styles.fact}>
          <dt>Family violence (T2)</dt>
          <Dd>
            {effective == null ? (
              <strong>A choice is needed</strong>
            ) : (
              <>
                <strong>{effective ? 'Y = Yes' : 'N = No'}</strong>{' '}
                <span className={styles.muted}>
                  {indicator.override == null ? '(as the relationships say)' : '(set by hand)'}
                </span>
              </>
            )}
          </Dd>
        </div>
      </dl>
      <p className={styles.muted}>{indicator.reason}</p>
      {canWrite && (
        <div className={styles.fieldGrid}>
          <SelectField
            id="nibrs-family-violence-override"
            label="Family violence"
            options={[
              { id: '', label: familyViolenceDerivedLabel(indicator) },
              { id: 'Y', label: 'Y = Yes, family violence' },
              { id: 'N', label: 'N = No, not family violence' },
            ]}
            // The stored value: a refused choice shows it again.
            selectedKey={familyViolenceValue(indicator)}
            isDisabled={isDisabled}
            onSelectionChange={(key) => {
              setProblem(undefined);
              setOverride(key === 'Y' ? true : key === 'N' ? false : null).catch((e: unknown) => setProblem(e));
            }}
          />
        </div>
      )}
      {problem !== undefined && (
        <SaveProblem
          error={problem}
          action="Could not save the family violence indicator"
          onDismiss={() => setProblem(undefined)}
        />
      )}
    </section>
  );
}
