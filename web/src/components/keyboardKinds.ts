// What a field tells the on-screen keyboard of a phone or tablet (roadmap 1.23, D11), spread into a TextField. A narrative or a
// description takes none of these: the browser's own is right for prose. A phone number is `type="tel"`.

/** A plate, a VIN, a serial, licence or document number, a code: capitals, and nothing corrected. */
export const typedInCapitals = { autoCapitalize: 'characters', spellCheck: false } as const;

/** What a person, a place, an organization or a make is called: a capital on each word, and nothing corrected. */
export const typedAsName = { autoCapitalize: 'words', spellCheck: false } as const;

/** Digits alone: a record number, a ZIP, a year, an age, a weight, a caliber. */
export const typedInDigits = { inputMode: 'numeric' } as const;
