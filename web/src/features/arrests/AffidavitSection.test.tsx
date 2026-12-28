// The affidavit section with its API replaced: what an arrest without one shows, writing, ticking, printing and marking one
// as sworn, what a sworn one offers, and what a reader who may not write sees.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { AgencySettings } from '../../api/agency';
import type { Narrative } from '../../api/narratives';
import { ApiProblem } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import type { CurrentUser } from '../../auth/session';
import { setDateTime } from '../../test/dateTime';
import { AffidavitSection, type AffidavitSectionProps } from './AffidavitSection';
import type { AffidavitSworn, ArrestAffidavit, ArrestAffidavits } from './api';
import { at } from './custodyFixtures';

const settings = {
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  ambiguousLocalTime: 'Ask',
  nonexistentLocalTime: 'Reject',
  narrativeLockTimeoutSeconds: 600,
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' },
} as AgencySettings;
const everything = [
  Permissions.recordsRead,
  Permissions.recordsWrite,
  Permissions.recordsDelete,
  Permissions.recordsPrint,
  Permissions.arrestWrite,
];
const userWith = (permissions: string[]) => ({ userId: 'me', permissions }) as unknown as CurrentUser;

let stored: ArrestAffidavits;
let reads = 0;
const calls: [string, ...unknown[]][] = [];
let refusal: ApiProblem | undefined;
let held: Promise<void> | undefined;
let heldRead: Promise<void> | undefined;

vi.mock('@tanstack/react-router', () => ({ useBlocker: () => ({ status: 'idle' }) }));
vi.mock('../../api/download', () => ({
  fetchFile: async (send: () => Promise<unknown>) => {
    await send();
    return { blob: new Blob(), fileName: 'Arrest-2026-0001-affidavit-1.pdf' };
  },
  saveFile: () => calls.push(['saved']),
}));
vi.mock('../../api/narratives', () => ({
  readNarrative: () => Promise.resolve(stored.affidavits.at(-1)?.statement),
  saveNarrative: (id: string, body: { content: string }) => {
    calls.push(['save statement', id, body]);
    stored = { ...stored, affidavits: stored.affidavits.map((a) => written(a, body.content)) };
    return Promise.resolve({ version: 'v2' });
  },
  deleteNarrative: (id: string) => {
    calls.push(['delete statement', id]);
    stored = { ...stored, affidavits: [] };
    return Promise.resolve(undefined);
  },
  narrativeLockRoutes: () => ({
    acquire: () => Promise.resolve({ lockedByUserId: 'me' }),
    renew: () => Promise.resolve(undefined),
    release: () => Promise.resolve(undefined),
    releaseUrl: '/release',
  }),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  arrestAffidavitsQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'affidavits'],
    queryFn: async () => {
      reads++;
      await heldRead;
      return stored;
    },
  }),
  startAffidavit: (id: string, replaces?: string) => {
    calls.push(['start', id, replaces]);
    if (refusal) return Promise.reject(refusal);
    const number = stored.affidavits.length + 1;
    stored = {
      ...stored,
      affidavits: [
        ...stored.affidavits.map((a) => (a.id === replaces ? { ...a, replacedByNumber: number } : a)),
        draft({ id: `a${number}`, number, replacesNumber: replaces ? 1 : null }),
      ],
    };
    return Promise.resolve(stored);
  },
  saveAffidavitChoices: async (_: string, id: string, body: Partial<ArrestAffidavit> & { form: string | null }) => {
    calls.push(['choices', id, body]);
    await held;
    if (refusal) throw refusal;
    stored = {
      ...stored,
      affidavits: stored.affidavits.map((a) =>
        a.id === id ? { ...a, ...body, ownForm: body.form, form: body.form ?? stored.agencyForm } : a,
      ),
    };
    return stored;
  },
  printAffidavit: (_: string, id: string) => () => {
    calls.push(['print', id]);
    stored = { ...stored, affidavits: stored.affidavits.map((a) => (a.id === id ? { ...a, prints: [print()] } : a)) };
    return Promise.resolve({ data: new Blob() });
  },
  affidavitPrintFile: (_: string, fileId: string) => () => {
    calls.push(['open', fileId]);
    return Promise.resolve({ data: new Blob() });
  },
  markAffidavitSworn: (_: string, id: string, body: AffidavitSworn) => {
    calls.push(['sworn', id, body]);
    if (refusal) return Promise.reject(refusal);
    stored = { ...stored, affidavits: stored.affidavits.map((a) => (a.id === id ? sworn({ id }) : a)) };
    return Promise.resolve(stored);
  },
  correctAffidavitMarking: (_: string, id: string, body: AffidavitSworn) => {
    calls.push(['correct', id, body]);
    return Promise.resolve(stored);
  },
}));

const print = (over: Partial<ArrestAffidavit['prints'][number]> = {}) => ({
  fileId: 'f1',
  outputNumber: 'P-26-000012',
  printedAt: at('2026-12-24T13:40'),
  printedBy: 'Rosa Morales',
  form: 'Oath',
  isCurrent: true,
  canOpen: true,
  ...over,
});
const narrative = (over: Partial<Narrative> = {}) =>
  ({
    id: 'n1',
    title: 'Probable cause affidavit 1',
    content: 'I saw the person take the drill.',
    version: 'v1',
    isLocked: false,
    lockedByUserId: null,
    isSupplement: false,
    createdAtUtc: '2026-12-24T19:00:00',
    updatedAtUtc: '2026-12-24T19:00:00',
    writtenBy: { name: 'Rosa Morales', badge: '4127', automatic: false },
    ...over,
  }) as unknown as Narrative;
const draft = (over: Partial<ArrestAffidavit> = {}): ArrestAffidavit => ({
  id: 'a1',
  number: 1,
  state: 'Draft',
  replacesNumber: null,
  replacedByNumber: null,
  statement: narrative({ content: '' }),
  chargeLineIds: ['l1', 'l2'],
  affiantIsWriter: false,
  affiantUserId: null,
  affiant: 'Dale Reyes, badge 4131',
  form: 'Oath',
  ownForm: null,
  missing: [],
  cannotPrint: null,
  printsAsDraft: false,
  prints: [],
  sworn: null,
  ...over,
});
const written = (a: ArrestAffidavit, content: string) => ({ ...a, statement: { ...a.statement, content } });
const sworn = (over: Partial<ArrestAffidavit> = {}) =>
  draft({
    state: 'Sworn',
    statement: narrative(),
    missing: null,
    prints: [print()],
    sworn: {
      signedHow: 'Paper',
      swornAt: at('2026-12-24T14:05'),
      oathGiverName: 'Ana Whitfield',
      oathGiverTitle: 'Magistrate',
      declarationCounty: null,
      signedFileId: 'f1',
      markedBy: 'Rosa Morales',
      markedAt: at('2026-12-24T14:20'),
      first: null,
      correctionReason: null,
      correctedBy: null,
      correctedAt: null,
    },
    ...over,
  });
/** A sworn one whose marking says something else. */
const markedAs = (over: Partial<NonNullable<ArrestAffidavit['sworn']>>, also: Partial<ArrestAffidavit> = {}) => {
  const one = sworn(also);
  return { ...one, sworn: one.sworn && { ...one.sworn, ...over } };
};
const read = (affidavits: ArrestAffidavit[], over: Partial<ArrestAffidavits> = {}): ArrestAffidavits => ({
  title: 'Probable cause affidavit',
  canWrite: true,
  notOffered: null,
  writerChoosesForm: false,
  agencyForm: 'Oath',
  oathGiverTitles: ['Magistrate', 'Judge', 'Peace Officer'],
  oathNote: 'A peace officer may give it only while on duty.',
  chargeLines: [
    { lineId: 'l1', offense: 'Theft', statute: 'PC 31.03(e)(4)', level: 'State jail felony' },
    { lineId: 'l2', offense: 'Evading arrest', statute: 'PC 38.04', level: 'Class A' },
  ],
  arrestingOfficer: 'Dale Reyes, badge 4131',
  timeZoneId: 'America/Chicago',
  affidavits,
  ...over,
});

const show = (now: ArrestAffidavits, over: Partial<AffidavitSectionProps> = {}) => {
  stored = now;
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <AffidavitSection
        arrestId="r1"
        user={userWith(everything)}
        settings={settings}
        arrestingOfficerId="reyes"
        {...over}
      />
    </QueryClientProvider>,
  );
};
const button = (name: string | RegExp) => screen.findByRole('button', { name });
const called = (what: string) => calls.filter(([c]) => c === what);

beforeEach(() => {
  calls.length = 0;
  reads = 0;
  refusal = undefined;
  held = undefined;
  heldRead = undefined;
});

describe('an arrest without an affidavit', () => {
  it('has one line with the button, and starting one opens its statement', async () => {
    const { container } = show(read([]));
    expect(await screen.findByRole('heading', { name: 'Probable cause affidavit' })).toBeInTheDocument();
    expect(container.querySelectorAll('section > *')).toHaveLength(2);

    await userEvent.click(await button('Write the affidavit'));
    const box = await screen.findByLabelText('Statement');
    await waitFor(() => expect(box).not.toHaveAttribute('readonly'));
    // The title and the kind are the document's, not the writer's.
    expect(screen.queryByLabelText(/Title/)).toBeNull();
    await userEvent.type(box, 'I stopped the van.');
    await userEvent.click(await button('Save'));
    expect(await screen.findByText('I stopped the van.')).toBeInTheDocument();
    expect(called('save statement')).toMatchObject([
      [
        'save statement',
        'n1',
        { title: 'Probable cause affidavit 1', content: 'I stopped the van.', changeKind: false },
      ],
    ]);
    // The focus stays with the affidavit that was written.
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Affidavit 1' })).toHaveFocus());
  });

  it('is not shown to a reader who could not write one', async () => {
    const { container } = show(read([], { canWrite: false }));
    await waitFor(() => expect(reads).toBe(1));
    expect(container).toBeEmptyDOMElement();
  });

  it("says why none is written on a juvenile's arrest", async () => {
    show(read([], { notOffered: "None is written here on a juvenile's arrest." }));
    expect(await screen.findByText("None is written here on a juvenile's arrest.")).toBeInTheDocument();
    expect(screen.queryByRole('button')).toBeNull();
  });

  it('says why one could not be started', async () => {
    refusal = new ApiProblem(422, {
      status: 422,
      code: 'arrest.narrative.closed',
      detail: 'The arrest is closed.',
    });
    show(read([]));
    await userEvent.click(await button('Write the affidavit'));
    expect(await screen.findByText(/The arrest is closed/)).toBeInTheDocument();
  });
});

describe('one that is not sworn', () => {
  it('saves each tick in turn, the later one with what was chosen before it', async () => {
    let release = () => {};
    held = new Promise((done) => (release = done));
    show(read([draft({ statement: narrative() })]));
    await userEvent.click(await screen.findByRole('checkbox', { name: /Evading arrest/ }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'I am the affiant, not Dale Reyes, badge 4131' }));
    // The second waits for the first, and nothing is printed from choices still being saved.
    expect(called('choices')).toHaveLength(1);
    expect(await button('Print to sign')).toBeDisabled();
    release();
    await waitFor(() => expect(called('choices')).toHaveLength(2));
    expect(called('choices').map((c) => c[2])).toEqual([
      { chargeLineIds: ['l1'], affiantIsWriter: false, form: null },
      { chargeLineIds: ['l1'], affiantIsWriter: true, form: null },
    ]);
    await waitFor(async () => expect(await button('Print to sign')).toBeEnabled());
    expect(screen.getByRole('checkbox', { name: /Evading arrest/ })).not.toBeChecked();
  });

  it('shows what is on file again when a choice is refused', async () => {
    show(read([draft({ statement: narrative() })]));
    const theft = await screen.findByRole('checkbox', { name: /Theft/ });
    refusal = new ApiProblem(422, { status: 422, code: 'arrest.affidavit.charge', detail: 'Not on this arrest.' });
    await userEvent.click(theft);
    expect(await screen.findByText(/Not on this arrest/)).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: /Theft/ })).toBeChecked();
  });

  it('saves a choice made while what is on file is read again after a refusal', async () => {
    show(read([draft({ statement: narrative() })]));
    const theft = await screen.findByRole('checkbox', { name: /Theft/ });
    let release = () => {};
    heldRead = new Promise((done) => (release = done));
    refusal = new ApiProblem(422, { status: 422, code: 'arrest.affidavit.charge', detail: 'Not on this arrest.' });
    await userEvent.click(theft);
    expect(await screen.findByText(/Not on this arrest/)).toBeInTheDocument();
    await waitFor(() => expect(reads).toBe(2));
    refusal = undefined;
    await userEvent.click(screen.getByRole('checkbox', { name: /Evading arrest/ }));
    release();
    await waitFor(() => expect(called('choices')).toHaveLength(2));
    // The one that was refused doesn't go with it.
    expect(called('choices')[1]?.[2]).toEqual({ chargeLineIds: ['l1'], affiantIsWriter: false, form: null });
    await waitFor(async () => expect(await button('Print to sign')).toBeEnabled());
    expect(screen.getByRole('checkbox', { name: /Evading arrest/ })).not.toBeChecked();
    expect(screen.getByRole('checkbox', { name: /Theft/ })).toBeChecked();
  });

  it('does not ask the arresting officer whether they are the affiant', async () => {
    show(read([draft({ statement: narrative() })]), { arrestingOfficerId: 'me' });
    expect(await screen.findByText('Dale Reyes, badge 4131')).toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: /affiant/ })).toBeNull();
  });

  it('lists what is missing, prints, and then marks that print as sworn', async () => {
    const { container } = show(
      read([draft({ statement: narrative(), missing: ['The place of the offense: the incident has no location.'] })]),
    );
    expect(await screen.findByText(/The place of the offense/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Mark as sworn' })).toBeNull();
    await userEvent.click(await button('Print to sign'));
    expect(await screen.findByText(/Swear to it aloud .* Then mark it as sworn here/)).toBeInTheDocument();
    expect(await screen.findByText(/P-26-000012/, { selector: 'span span' })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    await userEvent.click(await button('Mark as sworn'));
    const dialog = await screen.findByRole('dialog', { name: 'Mark affidavit 1 as sworn' });
    // The only print is named, not asked; the rest is what the paper says.
    expect(within(dialog).getByText(/Signed: print P-26-000012/)).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Mark as sworn' }));
    expect(within(dialog).getByText('Enter a date and time.')).toBeInTheDocument();
    expect(within(dialog).getByText('Enter who gave the oath.')).toBeInTheDocument();
    expect(within(dialog).getByText(/A peace officer may give it only while on duty/)).toBeInTheDocument();
    expect(called('sworn')).toHaveLength(0);

    setDateTime('Sworn on', '2026-12-24T14:05');
    await userEvent.type(within(dialog).getByLabelText(/Sworn before/), 'Ana Whitfield');
    await userEvent.click(within(dialog).getByRole('button', { name: /Their title/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Magistrate' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Mark as sworn' }));
    expect(await screen.findByText('Affidavit 1 is marked as sworn. Its text is locked.')).toBeInTheDocument();
    expect(called('sworn')).toEqual([
      [
        'sworn',
        'a1',
        {
          fileId: 'f1',
          swornAt: { at: '2026-12-24T14:05:00', choice: null },
          entryTimeZoneId: 'America/Chicago',
          oathGiverName: 'Ana Whitfield',
          oathGiverTitle: 'Magistrate',
        },
      ],
    ]);
    expect(screen.queryByRole('button', { name: /statement/ })).toBeNull();
  });

  it("puts the server's refusal on its field", async () => {
    refusal = new ApiProblem(422, {
      status: 422,
      code: 'arrest.affidavit.oath-giver.affiant',
      detail: "The affiant can't give their own oath.",
    });
    show(
      read([
        draft({ statement: narrative(), prints: [print(), print({ fileId: 'f2', outputNumber: 'P-26-000013' })] }),
      ]),
    );
    await userEvent.click(await button('Mark as sworn'));
    const dialog = await screen.findByRole('dialog');
    // Two prints say the same: which one was signed is asked.
    await userEvent.click(within(dialog).getByRole('button', { name: /Print that was signed/ }));
    await userEvent.click(await screen.findByRole('option', { name: /P-26-000013/ }));
    setDateTime('Sworn on', '2026-12-24T14:05');
    const name = within(dialog).getByLabelText(/Sworn before/);
    await userEvent.type(name, 'Dale Reyes');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Mark as sworn' }));
    await waitFor(() => expect(name).toHaveAccessibleDescription(/can't give their own oath/));
    expect(called('sworn')[0]?.[2]).toMatchObject({ fileId: 'f2', oathGiverTitle: null });
  });

  it('asks for a new print once it says something else', async () => {
    show(read([draft({ statement: narrative(), prints: [print({ isCurrent: false })] })]));
    expect(await screen.findByText(/has changed since it was last printed/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Mark as sworn' })).toBeNull();
  });

  it('lists only the prints that the reader may open', async () => {
    const prints = [print({ fileId: 'f2', outputNumber: 'P-26-000013' }), print({ isCurrent: false, canOpen: false })];
    show(read([draft({ statement: narrative(), prints })]));
    expect(await button('Open print P-26-000013')).toBeInTheDocument();
    expect(screen.queryByText(/P-26-000012/)).toBeNull();
  });

  it('prints a draft where it has no statement, and says it is not one to sign', async () => {
    show(read([draft({ printsAsDraft: true, missing: ['The statement: nothing is written yet.'] })]));
    await userEvent.click(await button('Print a draft'));
    expect(await screen.findByText(/is marked DRAFT and is not one to sign/)).toBeInTheDocument();
  });

  it('offers no print where a part may not be read, and never where the accused is a protected victim', async () => {
    const { unmount } = show(read([draft({ statement: narrative(), missing: null })]));
    expect(await screen.findByText(/Printing it needs permission/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Print/ })).toBeNull();
    unmount();
    show(read([draft({ statement: narrative(), missing: null, cannotPrint: 'The arrested person is a victim.' })]));
    expect(await screen.findByText('The arrested person is a victim.')).toBeInTheDocument();
    expect(screen.queryByText(/Printing it needs permission/)).toBeNull();
  });

  it('is deleted with its statement', async () => {
    show(read([draft({ statement: narrative() })]));
    await userEvent.click(await button('Delete affidavit 1'));
    await userEvent.click(await button('Delete affidavit'));
    expect(await screen.findByText('Affidavit 1 is deleted.')).toBeInTheDocument();
    expect(called('delete statement')).toEqual([['delete statement', 'n1']]);
    expect(await button('Write the affidavit')).toBeInTheDocument();
  });

  it('is only read by who may not write', async () => {
    show(read([draft({ statement: narrative() })], { canWrite: false }), { user: userWith([Permissions.recordsRead]) });
    expect(await screen.findByText('I saw the person take the drill.')).toBeInTheDocument();
    expect(screen.queryByRole('button')).toBeNull();
  });
});

describe('a declaration', () => {
  it('may end with an oath for one document, and its marking asks for the county and nobody else', async () => {
    show(
      read([draft({ statement: narrative(), form: 'Declaration', prints: [print({ form: 'Declaration' })] })], {
        writerChoosesForm: true,
        agencyForm: 'Declaration',
      }),
    );
    // Nobody swears to it, so nothing on the screen says so.
    expect(await button('Mark as signed')).toBeInTheDocument();
    expect(screen.queryByText(/sworn|swear/i)).toBeNull();
    await userEvent.click(await button('Mark as signed'));
    const dialog = await screen.findByRole('dialog', { name: 'Mark affidavit 1 as signed' });
    expect(within(dialog).queryByLabelText(/Sworn before/)).toBeNull();
    expect(within(dialog).queryByText(/A peace officer/)).toBeNull();
    setDateTime('Signed on', '2026-12-24T14:05');
    await userEvent.type(within(dialog).getByLabelText(/County/), 'Collin');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Mark as signed' }));
    expect(await screen.findByText('Affidavit 1 is marked as signed. Its text is locked.')).toBeInTheDocument();
    expect(called('sworn')).toHaveLength(1);
    expect(called('sworn')[0]?.[2]).toEqual({
      fileId: 'f1',
      swornAt: { at: '2026-12-24T14:05:00', choice: null },
      entryTimeZoneId: 'America/Chicago',
      declarationCounty: 'Collin',
    });
  });

  it('sends the choice of the oath, and none for what the agency uses', async () => {
    show(
      read([draft({ statement: narrative(), form: 'Declaration' })], {
        writerChoosesForm: true,
        agencyForm: 'Declaration',
      }),
    );
    await userEvent.click(await screen.findByRole('radio', { name: 'An oath before somebody else' }));
    await waitFor(() => expect(called('choices')).toHaveLength(1));
    await waitFor(() => expect(screen.getByRole('radio', { name: /An oath/ })).toBeChecked());
    await userEvent.click(screen.getByRole('radio', { name: 'A declaration under penalty of perjury' }));
    await waitFor(() => expect(called('choices')).toHaveLength(2));
    expect(called('choices').map((c) => (c[2] as { form: string | null }).form)).toEqual(['Oath', null]);
  });
});

describe('a sworn one', () => {
  it('that was declared says so, with its county', async () => {
    const said = { oathGiverName: null, oathGiverTitle: null, declarationCounty: 'Collin' };
    show(read([markedAs(said, { form: 'Declaration' })]));
    expect(await screen.findByText('Collin')).toBeInTheDocument();
    expect(screen.getAllByText('Declared')).toHaveLength(2);
    expect(screen.queryByText('Sworn')).toBeNull();
  });

  it('keeps what its marking first said in sight', async () => {
    const first = {
      swornAt: at('2026-12-24T14:01'),
      oathGiverName: 'Anna Whitfeld',
      oathGiverTitle: 'Magistrate',
      declarationCounty: null,
    };
    show(
      read([
        markedAs({
          correctionReason: 'Misspelled',
          correctedBy: 'Rosa Morales',
          correctedAt: at('2026-12-24T15:00'),
          first,
        }),
      ]),
    );
    expect(await screen.findByText(/^First marked: .*14:01.*, before Anna Whitfeld, Magistrate$/)).toBeInTheDocument();
  });

  it('offers no print to a reader who may not open one, and says when the signed one is no longer kept', async () => {
    const { unmount } = show(read([sworn({ prints: [print({ canOpen: false })] })]));
    expect(await screen.findByText('Ana Whitfield, Magistrate')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Open/ })).toBeNull();
    expect(screen.queryByText(/no longer kept/)).toBeNull();
    unmount();
    show(read([markedAs({ signedFileId: null }, { prints: [] })]));
    expect(await screen.findByText('The print that was signed is no longer kept.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Open/ })).toBeNull();
  });

  it('says when and before whom, opens the signed print, and is corrected with a reason', async () => {
    const { container } = show(read([sworn()]));
    expect(await screen.findByText('Ana Whitfield, Magistrate')).toBeInTheDocument();
    expect(screen.getByText('Dec 24, 2026, 14:05 CST')).toBeInTheDocument();
    expect(screen.queryByRole('checkbox')).toBeNull();
    expect(screen.queryByRole('button', { name: /Delete|statement/ })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(await button('Open the print that was signed'));
    await waitFor(() => expect(called('open')).toEqual([['open', 'f1']]));

    await userEvent.click(await button('Correct the marking'));
    const dialog = await screen.findByRole('dialog');
    const name = within(dialog).getByLabelText(/Sworn before/);
    expect(name).toHaveValue('Ana Whitfield');
    await userEvent.clear(name);
    await userEvent.type(name, 'Anna Whitfield');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save the correction' }));
    expect(within(dialog).getByText('Say why the marking is corrected.')).toBeInTheDocument();
    await userEvent.type(within(dialog).getByLabelText(/Why it is corrected/), 'Misspelled');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save the correction' }));
    expect(await screen.findByText('The marking of affidavit 1 is corrected.')).toBeInTheDocument();
    expect(called('correct')[0]?.[2]).toEqual({
      // As it was read, so it stays the same instant.
      swornAt: { at: '2026-12-24T14:05:00', choice: null },
      entryTimeZoneId: 'America/Chicago',
      oathGiverName: 'Anna Whitfield',
      oathGiverTitle: 'Magistrate',
      reason: 'Misspelled',
    });
  });

  it('is replaced by a new one that opens at its statement', async () => {
    show(read([sworn()]));
    await userEvent.click(await button('Write a replacement'));
    expect(await screen.findByLabelText('Statement')).toBeInTheDocument();
    expect(called('start')).toEqual([['start', 'r1', 'a1']]);
    expect(screen.getByText('Affidavit 2 is being written to replace it.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Write a replacement' })).toBeNull();
  });

  it('is folded away once its replacement is sworn', async () => {
    show(
      read([
        sworn({ state: 'Replaced', replacedByNumber: 2 }),
        sworn({ id: 'a2', number: 2, replacesNumber: 1, statement: narrative({ id: 'n2' }) }),
      ]),
    );
    const folded = await screen.findByText('Affidavit 1, replaced by affidavit 2');
    expect(folded.closest('details')).not.toHaveAttribute('open');
    expect(screen.getAllByRole('listitem')[0]).toHaveTextContent('Affidavit 2');
  });
});
