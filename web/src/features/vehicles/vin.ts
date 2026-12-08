// VIN and plate forms as the index compares them (VehicleNumbers, Modules.Records.Domain/Common/VehicleNumbers.cs), so
// a screen can say a VIN's warnings while the user types. The server stays the authority: it raises the same warnings
// and refuses a VIN with warnings and no reason (422 vehicle.vin-warning). Pure, and tested against the server's
// examples (vin.test.ts).

/** The warnings a VIN can raise (VinWarningCodes): none refuses a save, each is overridden with a reason (D2). */
export const VinWarnings = { lettersIoq: 'LETTERS_IOQ', checkDigit: 'CHECK_DIGIT', length: 'LENGTH' } as const;

/** VehicleNumbers: a conforming VIN's length, and the shortest and longest VIN kept. */
export const vinLimits = { conforming: 17, min: 5, max: 20, asTyped: 40 } as const;

/** NCIC LIC: a plate has 1 to 10 letters and digits (VehicleNumbers.PlateMaxLength); typed up to 20 characters. */
export const plateLimits = { max: 10, asTyped: 20 } as const;

/** Upper case A to Z and 0 to 9 only, or undefined when nothing is left (PropertyNumbers.Normalize). */
export function normalizeNumber(value: string | null | undefined): string | undefined {
  const n = (value ?? '').toUpperCase().replace(/[^A-Z0-9]/g, '');
  return n === '' ? undefined : n;
}

const weights = [8, 7, 6, 5, 4, 3, 2, 10, 0, 9, 8, 7, 6, 5, 4, 3, 2];

/** A character's check-digit value; -1 for I, O and Q, which have none. */
function transliterate(c: string): number {
  if (c >= '0' && c <= '9') return c.charCodeAt(0) - 48;
  const groups = ['AJ', 'BKS', 'CLT', 'DMU', 'ENV', 'FW', 'GPX', 'HY', 'RZ'];
  const i = groups.findIndex((g) => g.includes(c));
  return i < 0 ? -1 : i + 1;
}

/** Whether a 17-character VIN's 9th character is its check digit (North American rule, model year 1981 on). */
export function hasValidCheckDigit(vin: string): boolean {
  if (vin.length !== vinLimits.conforming) return false;
  let sum = 0;
  for (let i = 0; i < vin.length; i++) {
    const value = transliterate(vin.charAt(i));
    if (value < 0) return false;
    sum += value * (weights[i] ?? 0);
  }
  const remainder = sum % 11;
  return vin.charAt(8) === (remainder === 10 ? 'X' : String(remainder));
}

/**
 * The VIN as stored (VehicleNumbers.NormalizeVin): letters and digits upper-cased, and an 18-character entry starting
 * with I loses the I when the 17 left pass the check digit (a barcode's prefix, so a scanned VIN works, D22).
 */
export function normalizeVin(value: string | null | undefined): string | undefined {
  const n = normalizeNumber(value);
  if (n && n.length === vinLimits.conforming + 1 && n.startsWith('I') && hasValidCheckDigit(n.slice(1)))
    return n.slice(1);
  return n;
}

/** The warnings a normalised VIN raises, in the server's order (VehicleNumbers.WarningsFor); none for a conforming VIN. */
export function vinWarningsFor(vin: string): string[] {
  if (vin.length !== vinLimits.conforming) return [VinWarnings.length];
  if (/[IOQ]/.test(vin)) return [VinWarnings.lettersIoq];
  return hasValidCheckDigit(vin) ? [] : [VinWarnings.checkDigit];
}

/** What each warning means (VinWarningCodes.Describe). Holds no part of the VIN. */
export function describeVinWarning(code: string): string {
  switch (code) {
    case VinWarnings.lettersIoq:
      return 'A 17-character VIN never contains the letters I, O or Q; check for 1 and 0.';
    case VinWarnings.checkDigit:
      return 'The 9th character is not the check digit of the others; a misread character is usual (S and 5, B and 8, Z and 2).';
    case VinWarnings.length:
      return 'A VIN of a 1981 or newer vehicle has 17 characters.';
    default:
      return 'The VIN is unusual.';
  }
}

/** A stored vehicle's warnings, as the screens say them under the VIN: "accepted by override". */
export function acceptedWarningsText(codes: readonly string[]): string | undefined {
  if (codes.length === 0) return undefined;
  return `${codes.map(describeVinWarning).join(' ')} Accepted by override.`;
}
