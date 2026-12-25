// A filing against a victim who has a pseudonym and was arrested too (roadmap 1.27), for a user who may not see their name:
// the server gives the pseudonym and no name id, and the form still starts, edits and refiles, sending none.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { ApiProblem } from '../../api/problems';
import type { CaseFiling, CaseFilings } from './api';
import { canGoWith, defendantOptions, defendantSent, ownDefendant, shownName } from './filingDefendants';
import { caseDetail, filings } from './fixtures';

const sent: unknown[] = [];
const refusal: { next?: ApiProblem } = {};
vi.mock('@tanstack/react-router', () => ({ useBlocker: () => ({ status: 'idle' }) }));
vi.mock('../arrests/api', async (original) => ({
  ...(await original<typeof import('../arrests/api')>()),
  arrestCustodyQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'custody'],
    queryFn: () => Promise.reject(new Error('none')),
  }),
}));
vi.mock('./api', async (original) => {
  const real = await original<typeof import('./api')>();
  return {
    ...real,
    filingRoutes: {
      ...real.filingRoutes,
      start: (_: string, body: unknown) => Promise.resolve(sent.push(body)),
      update: (_: string, body: unknown) =>
        refusal.next ? Promise.reject(refusal.next) : Promise.resolve(sent.push(body)),
    },
  };
});

const { detailsValues, FilingForm } = await import('./FilingForms');

const charge = { chargeId: 'c1', offenseName: 'Assault', statute: null, level: null, dpsOffenseCode: null, counts: 1 };
const hiddenArrest = {
  arrestId: 'a1',
  recordNumber: 30001,
  arrestedAtUtc: '2026-11-20T18:00:00',
  arrestNum: 'AR-1',
  nameId: null,
  name: 'A.B. (pseudonym)',
  pseudonym: 'A.B.',
  nameWithheld: true,
  charges: [charge],
};
const suspectArrest = {
  ...hiddenArrest,
  arrestId: 'a2',
  arrestNum: 'AR-2',
  nameId: 'n2',
  name: 'Roe, Rick',
  pseudonym: null,
  nameWithheld: false,
};
const unnamedArrest = { ...suspectArrest, arrestId: 'a3', arrestNum: 'AR-3', nameId: null, name: null };
const suspect = {
  nameId: 'n2',
  name: 'Roe, Rick',
  dateOfBirth: '06/01/1980',
  roles: 'Suspect 1',
  isLikelyDefendant: true,
};
const choices = (over: Partial<CaseFilings> = {}) =>
  filings({
    canStartFiling: true,
    defendants: [suspect],
    arrests: [hiddenArrest, suspectArrest, unnamedArrest],
    offices: [{ id: 'o1', code: 'CA', label: 'County Attorney' }],
    ...over,
  } as Partial<CaseFilings>);
const filing = {
  id: 'f1',
  number: 1,
  status: 'Draft',
  defendantNameId: '00000000-0000-0000-0000-000000000000',
  defendantName: 'A.B. (pseudonym)',
  pseudonym: 'A.B.',
  nameWithheld: true,
  arrestId: 'a1',
  custodyStatus: 'OnBond',
  prosecutorOfficeId: 'o1',
  charges: [{ ...charge, sequence: 1 }],
  checklist: [],
} as unknown as CaseFiling;

function mount(kind: 'start' | 'edit' | 'refile', data: CaseFilings, on?: CaseFiling) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <FilingForm
        kind={kind}
        caseId="c1"
        detail={caseDetail()}
        data={data}
        filing={on}
        ctx={{ zone: 'America/Chicago', modes: { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' } }}
        onCancel={() => undefined}
        onDone={() => undefined}
      />
    </QueryClientProvider>,
  );
}
const field = (name: 'Defendant' | 'Arrest \\(optional\\)') =>
  screen.getByRole('button', { name: new RegExp(`${name}(?!, )`) });
const options = async (name: 'Defendant' | 'Arrest \\(optional\\)') => {
  await userEvent.click(field(name));
  return within(await screen.findByRole('listbox')).getAllByRole('option');
};
const send = async (name: string) => {
  sent.length = 0;
  await userEvent.click(screen.getByRole('button', { name }));
  await waitFor(() => expect(sent).toHaveLength(1));
  return sent[0];
};

describe('a filing against somebody the user may not see by name', () => {
  it('starts from their arrest, which goes with them, and sends no name record', async () => {
    mount('start', choices());
    const offered = await options('Defendant');
    expect(offered.map((o) => o.textContent)).toEqual([
      'Roe, Rick (06/01/1980) – Suspect 1',
      'A.B. (pseudonym) – Arrest AR-1',
    ]);
    await userEvent.click(screen.getByRole('option', { name: /^A\.B\./ }));
    expect((await options('Arrest \\(optional\\)')).map((o) => o.textContent)).toEqual(['AR-1 – A.B. (pseudonym)']);
    await userEvent.keyboard('{Escape}');
    expect(await send('Start filing')).toMatchObject({ defendantNameId: null, arrestId: 'a1' });
  });

  it('starts with them when nobody else is likely', () => {
    expect(detailsValues(choices({ defendants: [] }), undefined, 'start')).toMatchObject({
      defendant: 'withheld:a1',
      arrest: 'a1',
      custody: 'InCustody',
      charges: [{ chargeId: 'c1' }],
    });
  });

  it('is edited with them kept: no one else is offered, and why is said', async () => {
    mount('edit', choices(), filing);
    expect(screen.getByText(/Only a user who may see their name can choose another defendant/)).toBeInTheDocument();
    const offered = await options('Defendant');
    expect(offered.map((o) => o.textContent)).toEqual(['A.B. (pseudonym) – named on filing 1']);
    await userEvent.keyboard('{Escape}');
    expect(await send('Save draft')).toMatchObject({ defendantNameId: null, arrestId: 'a1' });
  });

  it('says a checklist note that may not be changed on that note', async () => {
    const item = (itemCode: string, label: string, note: string | null) => ({
      itemCode,
      label,
      answer: 'Included',
      note,
    });
    const answered = { ...filing, checklist: [item('REPORT', 'Report', null), item('STMT', 'Statement', 'Of [A.B.]')] };
    mount('edit', choices(), answered as unknown as CaseFiling);
    await userEvent.type(screen.getByRole('textbox', { name: 'Note, Statement' }), ' today');
    refusal.next = new ApiProblem(400, {
      title: 'Invalid',
      status: 400,
      code: 'validation',
      errors: { 'Checklist[1].Note': ['This text names a victim who has a pseudonym.'] },
    });
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    const link = await screen.findByRole('link', {
      name: 'Note, Statement: This text names a victim who has a pseudonym.',
    });
    delete refusal.next;
    await userEvent.click(link);
    expect(screen.getByRole('textbox', { name: 'Note, Statement' })).toHaveFocus();
  });

  it('is refiled against them, or against somebody else on the case', () => {
    expect(defendantOptions(choices(), filing, false).map((o) => o.label)).toEqual([
      'A.B. (pseudonym) – named on filing 1',
      'Roe, Rick (06/01/1980) – Suspect 1',
    ]);
    expect(detailsValues(choices(), filing, 'refile')).toMatchObject({ defendant: ownDefendant, arrest: 'a1' });
    expect([defendantSent(ownDefendant), defendantSent('withheld:a1'), defendantSent('n2')]).toEqual([
      null,
      null,
      'n2',
    ]);
  });

  it('takes an arrest of theirs or of no one named, and never offers theirs with somebody else', () => {
    const fitting = (defendant: string) =>
      [hiddenArrest, suspectArrest, unnamedArrest].filter((a) => canGoWith(a, defendant)).map((a) => a.arrestId);
    expect(fitting('')).toEqual(['a1', 'a2', 'a3']);
    expect(fitting('n2')).toEqual(['a2', 'a3']);
    expect(fitting('withheld:a1')).toEqual(['a1']);
    expect(fitting(ownDefendant)).toEqual(['a3']);
  });

  it('is never refiled against another protected person under the name of the first', async () => {
    const second = {
      ...hiddenArrest,
      arrestId: 'a4',
      arrestNum: 'AR-4',
      name: 'C.D. (pseudonym)',
      pseudonym: 'C.D.',
    };
    const data = choices({ arrests: [hiddenArrest, second, unnamedArrest] });
    const fitting = (isEdit: boolean) =>
      (data.arrests ?? []).filter((a) => canGoWith(a, ownDefendant, filing, isEdit)).map((a) => a.arrestId);
    expect([fitting(true), fitting(false)]).toEqual([
      ['a1', 'a3'],
      ['a1', 'a3'],
    ]);
    // Another arrest of the same person goes with a draft, which the server checks, and not with a refiling, which it would name.
    data.arrests?.push({ ...hiddenArrest, arrestId: 'a5', arrestNum: 'AR-5' });
    expect([fitting(true), fitting(false)]).toEqual([
      ['a1', 'a3', 'a5'],
      ['a1', 'a3'],
    ]);
    data.arrests?.pop();

    mount('refile', data, filing);
    const arrestsOffered = await options('Arrest \\(optional\\)');
    expect(arrestsOffered.map((o) => o.textContent)).toEqual(['None', 'AR-1 – A.B. (pseudonym)', 'AR-3']);
    await userEvent.keyboard('{Escape}');
    // Chosen as the defendant, the second is named as such, and going back to the first drops their arrest.
    await options('Defendant');
    await userEvent.click(screen.getByRole('option', { name: /^C\.D\./ }));
    expect(field('Defendant')).toHaveTextContent('C.D. (pseudonym) – Arrest AR-4');
    expect(field('Arrest \\(optional\\)')).toHaveTextContent('AR-4 – C.D. (pseudonym)');
    await options('Defendant');
    await userEvent.click(screen.getByRole('option', { name: /named on filing 1$/ }));
    expect(field('Arrest \\(optional\\)')).not.toHaveTextContent('AR-4');
    expect(await send('Start filing')).toMatchObject({ defendantNameId: null, arrestId: null });
  });

  it('is named with the pseudonym beside the name only for a user who sees both', () => {
    expect(shownName('Doe, Ann', 'A.B.', false)).toBe('Doe, Ann (pseudonym on file: use A.B. on anything that leaves)');
    expect(shownName('A.B. (pseudonym)', 'A.B.', true)).toBe('A.B. (pseudonym)');
    expect(shownName('Roe, Rick', null, false)).toBe('Roe, Rick');
  });
});
