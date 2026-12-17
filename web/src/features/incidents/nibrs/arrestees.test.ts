// The arrestee rows' links and findings: a finding names a record as the check writes it ("Arrest AR-2026-000002"),
// and only a whole name links, the longest first.
import { describe, expect, it } from 'vitest';
import type { NibrsArrestee, NibrsArrestRecord } from './api';
import {
  arresteeFindings,
  arresteeLine,
  arrestRecordHref,
  arrestRecordIsClassic,
  checkFindings,
  messageParts,
} from './arrestees';
import { emptyNibrs } from './testLists';

const record = (number: string, kind: 'Arrest' | 'Citation' = 'Arrest', recordNumber = 20003): NibrsArrestRecord => ({
  kind,
  id: `id-${number}`,
  number,
  isReportable: true,
  isPrimary: true,
  recordNumber,
});

const finding = (itemId: string | null, message = 'Enter the arrest offense (DE 45).') => ({
  errorNumber: '601',
  severity: 'Error' as const,
  segment: 'Arrestee',
  itemId,
  itemLabel: 'Arrestee 01',
  message,
});

const openable: NibrsArrestee = {
  sequenceNumber: 1,
  sequenceLabel: '01',
  multipleArresteeIndicator: 'N',
  canOpen: true,
  kind: 'Arrest',
  recordId: 'id-AR-1',
  transactionNumber: 'AR-1',
  arrestDate: '2026-06-16',
  typeOfArrest: 'O',
  details: null,
  records: [record('AR-1')],
  multipleArresteeMeaning: 'Not Applicable',
  typeOfArrestMeaning: 'On-View Arrest (without a warrant or previous incident report)',
};

describe('an arrestee row', () => {
  it('links its record to that record’s NIBRS section: a citation’s React one, an arrest’s classic page until B11', () => {
    expect(arrestRecordHref(record('AR-1'))).toBe('/arrests/20003#nibrs-section');
    expect(arrestRecordIsClassic(record('AR-1'))).toBe(true);
    expect(arrestRecordHref(record('CT-1', 'Citation', 30005))).toBe('/app/citations/id-CT-1#sec-nibrs');
    expect(arrestRecordIsClassic(record('CT-1', 'Citation', 30005))).toBe(false);
  });

  it('says DE 41 to 44 in a line', () => {
    expect(arresteeLine(openable)).toBe(
      'transaction AR-1 · arrested Jun 16, 2026 · on-view arrest (without a warrant or previous incident report) · DE 44: Not Applicable',
    );
  });

  it('lists its own findings, which the NIBRS check then leaves out; a row the reader may not open lists none', () => {
    const own = finding('id-AR-1');
    const other = { ...finding(null), segment: 'Offense', itemLabel: 'Offense 120' };
    const hidden = { ...finding('id-secret'), itemLabel: 'Arrestee 02' };
    const withheld: NibrsArrestee = { ...openable, sequenceNumber: 2, canOpen: false, recordId: null, records: null };
    const nibrs = emptyNibrs({ arrestees: [openable, withheld], findings: [own, other, hidden] });
    expect(arresteeFindings(openable, nibrs.findings)).toEqual([own]);
    expect(arresteeFindings(withheld, nibrs.findings)).toEqual([]);
    expect(checkFindings(nibrs)).toEqual([other, hidden]);
  });
});

describe('a finding’s message', () => {
  it('links each name of the row’s records in it', () => {
    const ar = record('AR-2026-000002');
    expect(messageParts('Enter the arrest offense (DE 45) on Arrest AR-2026-000002.', [ar])).toEqual([
      { text: 'Enter the arrest offense (DE 45) on ' },
      { text: 'Arrest AR-2026-000002', record: ar },
      { text: '.' },
    ]);
  });

  it('counts only a whole name, and tries the longest first', () => {
    const short = record('A-12');
    const long = record('A-123');
    expect(messageParts('Arrest A-123 and Arrest A-12', [short, long])).toEqual([
      { text: 'Arrest A-123', record: long },
      { text: ' and ' },
      { text: 'Arrest A-12', record: short },
    ]);
    expect(messageParts('Arrest A-123', [short])).toEqual([{ text: 'Arrest A-123' }]);
    expect(messageParts('See Citation A-12', [short])).toEqual([{ text: 'See Citation A-12' }]);
  });
});
