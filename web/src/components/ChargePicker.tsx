// Search the agency's charge catalogue as you type and choose a charge with Enter (ChargeSearchModal on the Blazor
// pages). Shared by every record that carries charges: incidents, arrests, citations. What an option shows comes from
// the server's catalogue: a state's code (the DPS code in Texas) appears only on a charge that carries one, so the
// picker holds no state's code list of its own. The server lists the charges that cite a statute first; one that cites
// none (citesStatute false: a generic charge, or one recorded without its statute) says "no statute" where the statute
// would be. Search needs charge.read; the caller offers the picker only then.
import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { chargeSearchQuery, type Charge } from '../api/lookups';
import { SearchComboBox } from './SearchComboBox';
import { formatWallDate } from '../time/wallClock';
import { useDebounced } from './useDebounced';
import styles from './pickers.module.css';

/** "Felony 2 · PC 22.02 · DPS 13150008 · NIBRS 13A Aggravated Assault", as ChargeSummary.razor joins it. */
export function chargeSummary(c: {
  levelLabel?: string | null | undefined;
  statuteCitation?: string | null | undefined;
  dpsOffenseCode?: string | null | undefined;
  nibrsLabel?: string | null | undefined;
}) {
  return [
    c.levelLabel,
    c.statuteCitation,
    c.dpsOffenseCode ? `DPS ${c.dpsOffenseCode}` : undefined,
    c.nibrsLabel ? `NIBRS ${c.nibrsLabel}` : undefined,
  ]
    .filter(Boolean)
    .join(' · ');
}

/**
 * An option's line: the statute in full ("PC 30.02(c)(2)"), or "no statute" for a charge that cites none, whose
 * statute, if it has one, is the DPS list's "X CLASS C" marker for its generic Class C codes (the server now words that "no statute" in statuteLabel too).
 */
function chargeOptionSummary(c: Charge) {
  const statute = c.citesStatute === false ? 'no statute' : c.statuteLabel || c.statuteCitation;
  return chargeSummary({ ...c, statuteCitation: statute });
}

export interface ChargePickerProps {
  /** The input's id, for links to it. */
  id: string;
  label?: string;
  /** The date (yyyy-mm-dd, in the record's zone) the charges must be in effect on; none: today's charges. */
  effectiveOn: string | undefined;
  /** Only citation-eligible charges (a citation's picker). */
  citationEligibleOnly?: boolean;
  /** What the field asks for, in place of the record pages' words about the occurred-on time. */
  description?: string;
  /** Whether a charge is already on the record: marked, and the caller decides what choosing it does. */
  isChosen?: (chargeId: string) => boolean;
  onChoose: (charge: Charge) => void;
}

export function ChargePicker({
  id,
  label = 'Add an offense',
  effectiveOn,
  citationEligibleOnly,
  description,
  isChosen = () => false,
  onChoose,
}: ChargePickerProps) {
  const [text, setText] = useState('');
  const term = useDebounced(text.trim());
  const search = useQuery({
    ...chargeSearchQuery(term, effectiveOn, citationEligibleOnly),
    enabled: term.length >= 2,
  });
  // Only results for what is typed now: an earlier term's answer is never listed, so Enter cannot choose it.
  const results = term.length >= 2 && term === text.trim() && !search.isPlaceholderData ? (search.data ?? []) : [];

  return (
    <SearchComboBox<Charge>
      id={id}
      label={label}
      placeholder="Words, a statute or a code"
      description={
        search.isError
          ? 'Could not search the charges. Try again.'
          : description
            ? description
            : effectiveOn
              ? `Charges in effect on ${formatWallDate(effectiveOn)}.`
              : 'Enter when it occurred to see the charges in effect then.'
      }
      inputValue={text}
      onInputChange={setText}
      items={results}
      isLoading={search.isFetching || term !== text.trim()}
      emptyText={search.isError ? 'Could not search the charges. Try again.' : 'No charge matches.'}
      getKey={(c) => c.id}
      textValue={(c) => `${c.offenseName}, ${chargeOptionSummary(c)}${isChosen(c.id) ? ', already on the record' : ''}`}
      renderItem={(c) => (
        <span className={styles.option}>
          <span>
            {c.offenseName}
            {isChosen(c.id) && <span className={styles.tag}>Already added</span>}
          </span>
          <span className={styles.optionSub}>{chargeOptionSummary(c)}</span>
        </span>
      )}
      onChoose={(c) => {
        onChoose(c);
        setText('');
      }}
    />
  );
}
