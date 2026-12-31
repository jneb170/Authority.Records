// The filing forms' rules without the screen: what each refuses before sending (the validators they mirror), what a
// form opens with, and the offense date the charge picker searches on.
import { flatErrors } from '../../components/form';
import type { CaseFiling, CaseFilings } from './api';
import { actSchema, detailsSchema, detailsValues, offenseDate } from './FilingForms';
import { caseDetail, filings } from './fixtures';

const assault = { chargeId: 'c1', label: 'Assault', counts: 1, keep: true };
const act = {
  method: '',
  caseNumber: '',
  certified: false,
  decision: '',
  declineReason: '',
  note: '',
  accepted: [assault],
  taskType: '',
  taskDue: '2026-12-04',
};
const messages = (r: { success: boolean; error?: { issues: { message: string }[] } }) =>
  r.success ? [] : (r.error?.issues.map((i) => i.message) ?? []);

describe('sending a filing or a disclosure', () => {
  it('needs the certification, and for a filing how it was sent', () => {
    expect(messages(actSchema('file').safeParse(act))).toEqual([
      'Say how the case was sent to the prosecutor.',
      'Certify the disclosure first.',
    ]);
    expect(messages(actSchema('disclose').safeParse(act))).toEqual(['Certify the disclosure first.']);
    expect(actSchema('file').safeParse({ ...act, method: 'Email', certified: true }).success).toBe(true);
  });
});

describe("the prosecutor's decision", () => {
  const decide = (over: Partial<typeof act>) => messages(actSchema('decide').safeParse({ ...act, ...over }));

  it('asks why a filing was declined, and what a returned one needs', () => {
    expect(decide({ decision: 'Declined' })).toEqual(['Choose why the prosecutor declined.']);
    expect(decide({ decision: 'Returned' })).toEqual(['Say what the prosecutor asked for.']);
    expect(decide({ decision: 'Returned', note: 'Get the video.' })).toEqual([]);
  });

  it('keeps at least one charge as accepted', () => {
    expect(decide({ decision: 'Accepted', accepted: [{ ...assault, keep: false }] })).toEqual([
      'Keep at least one charge, as accepted.',
    ]);
    expect(decide({ decision: 'Accepted' })).toEqual([]);
  });

  it('asks when a task made of a return is due', () => {
    expect(
      decide({ decision: 'Returned', note: 'Get the video.', taskType: 'ProsecutorConference', taskDue: '' }),
    ).toEqual(['Choose when the task is due.']);
    expect(decide({ decision: 'Returned', note: 'Get the video.', taskType: '', taskDue: '' })).toEqual([]);
  });
});

describe('the details of a filing', () => {
  const base = { defendant: 'n1', arrest: '', custody: 'OnBond', office: 'o1', checklist: [] };

  it('needs a charge from the catalog, with counts from 1 to 99', () => {
    expect(messages(detailsSchema.safeParse({ ...base, charges: [] }))).toEqual([
      'Add at least one charge from the charge catalog.',
    ]);
    expect(
      messages(detailsSchema.safeParse({ ...base, charges: [{ chargeId: 'c', label: 'x', counts: '0' }] })),
    ).toEqual(['Counts from 1 to 99.']);
    expect(detailsSchema.safeParse({ ...base, charges: [{ chargeId: 'c', label: 'x', counts: '2' }] }).success).toBe(
      true,
    );
  });

  it('starts a new filing with the likely defendant, and a refile as the returned filing was', () => {
    const data = filings({
      defendants: [
        { nameId: 'n0', name: 'Other', dateOfBirth: null, roles: 'Witness', isLikelyDefendant: false },
        { nameId: 'n1', name: 'Doyle', dateOfBirth: null, roles: 'Arrestee 1', isLikelyDefendant: true },
      ],
    } as Partial<CaseFilings>);
    expect(detailsValues(data, undefined, 'start')).toMatchObject({
      defendant: 'n1',
      arrest: '',
      custody: 'AtLargeNoWarrant',
      office: '',
      charges: [],
    });
    const returned = {
      defendantNameId: 'n0',
      arrestId: null,
      custodyStatus: 'InCustody',
      prosecutorOfficeId: 'o2',
      charges: [
        {
          sequence: 1,
          chargeId: 'c9',
          offenseName: 'Theft',
          statute: 'PC 31.03',
          level: null,
          dpsOffenseCode: null,
          counts: 2,
        },
      ],
      checklist: [{ itemCode: 'Video', label: 'Video', answer: 'Included', answerLabel: 'Included', note: null }],
    } as unknown as CaseFiling;
    const refile = detailsValues(data, returned, 'refile');
    expect(refile).toMatchObject({ defendant: 'n0', custody: 'InCustody', office: 'o2', checklist: [] });
    expect(refile.charges).toEqual([{ chargeId: 'c9', label: 'Theft · PC 31.03', counts: '2' }]);
    expect(detailsValues(data, returned, 'edit').checklist).toHaveLength(1);
  });
});

describe('a new filing from the likely defendant’s arrest', () => {
  it('starts from the arrest and its charges, in custody, with the only office', () => {
    const data = filings({
      defendants: [{ nameId: 'n1', name: 'Doyle', dateOfBirth: null, roles: 'Arrestee 1', isLikelyDefendant: true }],
      arrests: [
        {
          arrestId: 'a1',
          nameId: 'n1',
          charges: [
            {
              chargeId: 'c1',
              offenseName: 'Assault',
              statute: 'PC 22.01',
              level: null,
              dpsOffenseCode: null,
              counts: 3,
            },
          ],
        },
      ],
      offices: [{ id: 'o1', label: 'County Attorney' }],
    } as unknown as Partial<CaseFilings>);
    expect(detailsValues(data, undefined, 'start')).toMatchObject({
      defendant: 'n1',
      arrest: 'a1',
      custody: 'InCustody',
      office: 'o1',
      charges: [{ chargeId: 'c1', label: 'Assault · PC 22.01', counts: '3' }],
    });
  });
});

describe('the errors the summary lists', () => {
  it('brings up those inside the lists by their paths', () => {
    const errors = {
      office: { type: 'custom', message: "Choose the prosecutor's office." },
      charges: [undefined, { counts: { type: 'custom', message: 'Counts from 1 to 99.' } }],
      checklist: { root: { type: 'custom', message: 'Answer it.' } },
    };
    expect(flatErrors(errors as never)).toEqual({
      office: { message: "Choose the prosecutor's office." },
      'charges.1.counts': { message: 'Counts from 1 to 99.' },
      checklist: { message: 'Answer it.' },
    });
  });
});

describe('the offense date the charges are searched on', () => {
  it("is the incident's date in the agency's calendar, not the UTC date", () => {
    // 21:30 in Chicago on the 20th is already the 21st in UTC.
    const detail = caseDetail({}, { incidentOccurredOn: '2026-11-21T03:30:00' });
    expect(offenseDate(detail, 'America/Chicago')).toBe('2026-11-20');
    expect(offenseDate(caseDetail({}, { incidentOccurredOn: null }), 'America/Chicago')).toBeUndefined();
  });
});
