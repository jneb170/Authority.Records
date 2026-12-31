// What a burglary's page asks of its own (roadmap 4.13, entry by type, "Burglary"): whether they got in and how, beside what
// happened, and how many rooms or units, under the kind of place that makes the state count them. The answers are in burglary.ts.
import { ChoiceField, yesNo } from '../../../components/ChoiceField';
import { TextField } from '../../../components/fields';
import { forceTried, premisesTyped, waysIn, type BurglaryAnswers, type MethodOfEntry } from './burglary';

export const premisesId = 'entry-premises';

interface PartProps {
  answers: BurglaryAnswers;
  onChange: (changed: Partial<BurglaryAnswers>) => void;
}

/** The pattern's one plain question for attempted or completed, and the force: one fact, asked in the words that fit the answer. */
export function EntryPart({ answers, onChange }: PartProps) {
  return (
    <>
      <ChoiceField
        id="entry-got-in"
        label="Did they get in?"
        options={yesNo}
        value={answers.gotIn}
        onChange={(gotIn) => onChange({ gotIn: gotIn as BurglaryAnswers['gotIn'] })}
      />
      {answers.gotIn === 'yes' && (
        <ChoiceField
          id="entry-way-in"
          label="How did they get in?"
          options={waysIn}
          value={answers.methodOfEntry}
          onChange={(method) => onChange({ methodOfEntry: method as MethodOfEntry })}
        />
      )}
      {answers.gotIn === 'no' && (
        <ChoiceField
          id="entry-force-tried"
          label="Did they use force?"
          description="A door that was kicked and held is force."
          options={forceTried}
          value={answers.methodOfEntry}
          onChange={(method) => onChange({ methodOfEntry: method as MethodOfEntry })}
        />
      )}
    </>
  );
}

/** How many rooms or units (data element 10): the state takes the number at a hotel and at rented storage, and nowhere else. */
export function PremisesPart({ answers, onChange, error }: PartProps & { error?: string | undefined }) {
  return (
    <TextField
      id={premisesId}
      label={
        answers.gotIn === 'no' ? 'How many rooms or units did they try?' : 'How many rooms or units did they enter?'
      }
      description="The state counts them at a hotel and at rented storage. From 1 to 99."
      value={answers.premisesEntered}
      onChange={(text) => onChange({ premisesEntered: premisesTyped(text) })}
      inputMode="numeric"
      maxLength={2}
      autoComplete="off"
      error={error}
    />
  );
}
