// The files of a filing packet (roadmap 1.8, D26), in words shared by the filings list and the forms that send one.

export const filesText = (count: number) => (count === 1 ? '1 file' : `${count} files`);

/** What no packet holds, as the server's packet and statement say it (FilingLeftOut.NeverSent). */
export const neverSent =
  'other details of the report, the case, the arrests, the citations and the property, such as booking, family violence and offense coding; what is recorded only on the warrants, protection orders, dispatch calls, field contacts, vehicles, people and places of the report, its arrests, its citations and its property, their files and photos included; arrests, citations and property that are not on the report, and arrests and citations of a juvenile other than the defendant, their narratives, files and photos included; anything that a court order closed; physical evidence; digital evidence kept in another system; what was deleted, or removed from a record, and is still held';

/** What a filing leaves out, said to its reader: the statement says it as the officer who signs. */
export const leftOutFor = (notSent: string[]) =>
  notSent.map((left) => left.replace('that I cannot', 'that you cannot'));

/** Held back can mean that it may name somebody, which the officer is not told: the records office decides how it goes. */
export const arrangeLeftOut = 'If any of it must be disclosed, arrange it with the records office.';

export const sentence = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

/** Who makes the copy the prosecutor is given, where this user's own leaves files out (D12). */
export const someoneElseDownloads =
  "Somebody who may see protected victims' names must download the packet the prosecutor is given.";
