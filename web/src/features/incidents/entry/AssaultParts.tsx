// The questions of an assault (roadmap 4.13, entry by type, "Assault or family violence"), on the entry page and in "Change type".
import { ChoiceField } from '../../../components/ChoiceField';
import { kindWords } from '../../../components/entryWords';
import { kindsOfAssault, type AssaultAnswers, type KindOfAssault } from './assault';

export const whatTheyDidId = 'entry-what-they-did';

/** "What did they do?", where the type has not chosen one: the officer chooses the class, and nothing else on the page changes it. */
export function WhatTheyDid({
  value,
  onChange,
  error,
}: {
  value: AssaultAnswers['whatTheyDid'];
  onChange: (value: KindOfAssault) => void;
  error?: string | undefined;
}) {
  return (
    <ChoiceField
      id={whatTheyDidId}
      label="What did they do?"
      options={kindsOfAssault.map((k) => ({ id: k.id, label: kindWords('Assault', k.id) }))}
      value={value}
      onChange={(kind) => onChange(kind as KindOfAssault)}
      error={value === '' ? error : undefined}
    />
  );
}
