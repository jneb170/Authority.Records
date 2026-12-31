// What a fraud's page asks beyond what every crime's does (roadmap 4.13, entry by type, "Fraud or identity theft"): what kind it
// was. Apart from the page and from fills.ts, which works out the state report's answers from it.

/** "What kind?": each kind is one offense, by the server's name for it, in the specification's order. */
export const kindsOfFraud = [
  { id: 'FalseStory', offense: '26A' },
  { id: 'CardOrCashMachine', offense: '26B' },
  { id: 'Impersonation', offense: '26C' },
  { id: 'BenefitClaim', offense: '26D' },
  { id: 'WireOrPhone', offense: '26E' },
  { id: 'IdentityUsed', offense: '26F' },
  { id: 'AccountBrokenInto', offense: '26G' },
] as const;
export type KindOfFraud = (typeof kindsOfFraud)[number]['id'];

/** How a sentence says it was done, for each kind: what was reported, and nothing more of how. */
export const fraudWords: Readonly<Record<KindOfFraud, string>> = {
  FalseStory: 'by a trick or a false story',
  CardOrCashMachine: 'by the use of a card or a cash machine',
  Impersonation: 'by somebody pretending to be someone else',
  BenefitClaim: 'by a benefit claim',
  WireOrPhone: 'by a call or a message',
  IdentityUsed: 'by the use of somebody’s identity',
  AccountBrokenInto: 'by breaking into a computer or an account',
};

/** What a fraud's page holds beyond what every crime's does. Kept when the type is changed, and filed by a fraud alone. */
export interface FraudAnswers {
  /** "What kind of fraud?", where the type has not chosen one. */
  kindOfFraud: '' | KindOfFraud;
}
export const noFraudAnswers: FraudAnswers = { kindOfFraud: '' };

/** The kind the type chose ahead, else the officer's answer; undefined until one of them says. */
export const fraudOf = (a: FraudAnswers, typeKind: string | null | undefined) =>
  kindsOfFraud.find((k) => k.id === typeKind) ?? kindsOfFraud.find((k) => k.id === a.kindOfFraud);

/** The kind an offense of this page stands for, as a saved report holds it. */
export const kindOfFraudOffense = (offenseCode: string): FraudAnswers['kindOfFraud'] =>
  kindsOfFraud.find((k) => k.offense === offenseCode)?.id ?? '';

/**
 * What is commonest to lose in a fraud, by its property description (data element 15), in the order its list begins with: money, a
 * credit or debit card, an identity, identity documents, a check. An account is money, or the identity used to open it.
 */
export const lostFirst: readonly string[] = ['20', '09', '66', '65', '21'];

/**
 * Those of them, with other papers, that have no make, model or colour, and whose number is a card's, an account's or a person's own:
 * the page never asks for it (E18, rule 5).
 */
const papersAndNumbers: readonly string[] = [...lostFirst, '22', '48'];
export const isPaperOrNumber = (descriptionCode: string) => papersAndNumbers.includes(descriptionCode);

/** Those the state report counts at $0 whatever anybody says (errors 351 and 391): the money got with one is an item of its own. */
const countedAtNothing: readonly string[] = ['09', '22', '48', '65', '66'];
export const hasNoValue = (descriptionCode: string) => countedAtNothing.includes(descriptionCode);

/** The offenses a law on what a report of identity theft says is about: an identity used, or a card's information. */
const namedByIdentityLaw: readonly string[] = ['26B', '26F'];
export const asksIdentityLaw = (offenseCodes: readonly string[]) =>
  offenseCodes.some((code) => namedByIdentityLaw.includes(code));
