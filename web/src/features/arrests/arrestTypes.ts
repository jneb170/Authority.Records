// What each arrest type says (arrest to court, D18): how the arrest came about, in a sentence an officer can choose by.
// Only the agency's own types that keep a standard code are described, by the agency's names for them: what a type the
// agency made means, or one kept from before ("Custodial"), is the agency's to say.
const meanings: Record<string, string> = {
  OnView: 'an arrest without a warrant, on probable cause.',
  Warrant: 'an arrest on a warrant your agency holds.',
  WarrantOtherAgency: 'an arrest on a warrant another agency holds.',
  TurnedSelfIn: 'the person came in because they knew they were wanted.',
  Summons: 'the person was cited or summoned, and not taken into custody.',
  OtherAgency: 'another agency made the arrest.',
};

/** The field's help, or none when the agency has no standard type. */
export function arrestTypeHelp(items: readonly { value: string; label: string }[] | undefined): string | undefined {
  const known = (items ?? []).flatMap((i) => {
    const meaning = Object.hasOwn(meanings, i.value) ? meanings[i.value] : undefined;
    return meaning ? [`${i.label}: ${meaning}`] : [];
  });
  return known.length > 0 ? `How the arrest came about. ${known.join(' ')}` : undefined;
}
