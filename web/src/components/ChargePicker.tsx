// Search the agency's charge catalogue as you type and choose a charge with Enter (ChargeSearchModal on the Blazor
// pages). Shared by every record that carries charges: incidents, arrests, citations. What an option shows comes from
// the server's catalogue: a state's code (the DPS code in Texas) appears only on a charge that carries one, so the
// picker holds no state's code list of its own. A charge that cites no statute (citesStatute false: a generic charge, or
// one recorded without its statute) says "no statute" where the statute would be. Search needs charge.read; the caller
// offers the picker only then.
//
// The server also does the finding (post-MVP item 11): shorthand ("BMV"), a statute's section, the agency's own order and
// a value ("theft 450"). The picker only shows what the answer says: a readable name above the state's literal, which
// stays what the record will say; and the charge a typed value suggests, marked as graded by value alone, since the
// statute grades some cases without regard to value and the officer still chooses. Where no charge offered is for the
// value (a citation takes fine-only charges), those of another grade stay listed and say so.
import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { chargeSearchQuery, type Charge } from '../api/lookups';
import { SearchComboBox } from './SearchComboBox';
import { formatWallDate } from '../time/wallClock';
import { useDebounced } from './useDebounced';
import { useReportTyping } from './useReportTyping';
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

const dollars = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', maximumFractionDigits: 2 });

/** "$450" or "$1,200.50": the value as typed, with cents only where there are some. */
export function formatChargeValue(value: number) {
  return Number.isInteger(value) ? dollars.format(value).replace(/\.00$/, '') : dollars.format(value);
}

/** The words on the charge a typed value suggests, or on one of another grade where none offered is for the value. */
function valueNote(c: Charge) {
  if (c.suggestedForValue != null) return `For a value of ${formatChargeValue(c.suggestedForValue)}, by value alone`;
  if (c.notForValue != null) return `Not for a value of ${formatChargeValue(c.notForValue)}`;
  return undefined;
}

/** What the offense is called in the list: the readable name where the server gives one, else the catalog's name. */
function chargeTitle(c: Charge) {
  return c.readableName || c.offenseName;
}

/** The option's second line: under a readable name the state's literal comes first, as the record will say it. */
function chargeOptionLine(c: Charge) {
  return c.readableName ? `${c.offenseName} · ${chargeOptionSummary(c)}` : chargeOptionSummary(c);
}

export interface ChargePickerProps {
  /** The input's id, for links to it. */
  id: string;
  label?: string;
  /** The date (yyyy-mm-dd, in the record's zone) the charges must be in effect on; none: those with no end date. */
  effectiveOn: string | undefined;
  /** Only citation-eligible charges (a citation's picker). */
  citationEligibleOnly?: boolean;
  /** What the field asks for, in place of the record pages' words about the occurred-on time. */
  description?: string;
  /** Whether a charge is already on the record: marked, and the caller decides what choosing it does. */
  isChosen?: (chargeId: string) => boolean;
  onChoose: (charge: Charge) => void;
  /** Told whether the box holds text of which nothing is chosen: the part it stands in stays open meanwhile. */
  onTyping?: ((typing: boolean) => void) | undefined;
}

export function ChargePicker({
  id,
  label = 'Add an offense',
  effectiveOn,
  citationEligibleOnly,
  description,
  isChosen = () => false,
  onChoose,
  onTyping,
}: ChargePickerProps) {
  const [text, setText] = useState('');
  useReportTyping(text, onTyping);
  const term = useDebounced(text.trim());
  const search = useQuery({
    ...chargeSearchQuery(term, effectiveOn, citationEligibleOnly),
    enabled: term.length >= 2,
  });
  // Only results for what is typed now: an earlier term's answer is never listed, so Enter cannot choose it.
  const results = term.length >= 2 && term === text.trim() && !search.isPlaceholderData ? (search.data ?? []) : [];
  // Several grades by value are listed and no value was typed: say what typing one does. A citation's picker offers one
  // grade (its charges are all Class C in Texas), so there is none to choose.
  const askValue =
    new Set(results.filter((c) => c.gradedByValue).map((c) => c.levelLabel)).size > 1 &&
    results.every((c) => valueNote(c) === undefined) &&
    !/\d/.test(text);

  return (
    <SearchComboBox<Charge>
      id={id}
      label={label}
      placeholder="Words, a statute or a code"
      description={
        search.isError
          ? 'Could not search the charges. Try again.'
          : askValue
            ? 'Add the value to see its grade, for example: theft 450.'
            : description
              ? description
              : effectiveOn
                ? `Charges in effect on ${formatWallDate(effectiveOn)}.`
                : 'Enter when it occurred to see the charges in effect then.'
      }
      help="Type words, a statute’s section, a code or a shorthand your agency uses."
      inputValue={text}
      onInputChange={setText}
      items={results}
      isLoading={search.isFetching || term !== text.trim()}
      emptyText={search.isError ? 'Could not search the charges. Try again.' : 'No charge matches.'}
      getKey={(c) => c.id}
      textValue={(c) =>
        [chargeTitle(c), valueNote(c), chargeOptionLine(c), isChosen(c.id) ? 'already on the record' : undefined]
          .filter(Boolean)
          .join(', ')
      }
      renderItem={(c) => (
        <span className={styles.option}>
          <span>
            {chargeTitle(c)}
            {valueNote(c) && <span className={styles.tag}>{valueNote(c)}</span>}
            {isChosen(c.id) && <span className={styles.tag}>Already added</span>}
          </span>
          <span className={styles.optionSub}>{chargeOptionLine(c)}</span>
        </span>
      )}
      onChoose={(c) => {
        onChoose(c);
        setText('');
      }}
    />
  );
}
