// The merge screen (classic retirement B9) with the router, the session and the API replaced: the two numbers checked
// before they go in the URL; both names side by side, the older surviving by default, with only the counts the server
// gives; each differing field's value chosen, a new survivor starting from its own defaults; what stops the merge said
// and the button held; a reason required; the merge confirmed and sent with what was chosen, and what it did said.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../../api/problems';
import type { MergePreview, MergeRequest, MergeResult } from './duplicatesApi';
import type { MergeSearch } from './duplicatesSearch';

const navigate = vi.fn<(nav: { search: MergeSearch }) => void>();
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, params }: { children: ReactNode; to: string; params?: { recordNumber?: string } }) => (
    <a href={`/app${params?.recordNumber ? `/names/by-number/${params.recordNumber}` : to}`}>{children}</a>
  ),
  useNavigate: () => navigate,
  useBlocker: () => ({ status: 'idle' }),
}));
let permissions: string[] = [];
vi.mock('../../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));

let preview: MergePreview;
let failure: unknown;
let reads = 0;
const merge = vi.fn<(body: MergeRequest) => Promise<MergeResult>>();
vi.mock('./duplicatesApi', async (original) => ({
  ...(await original<typeof import('./duplicatesApi')>()),
  mergePreviewQuery: (first: number, second: number) => ({
    queryKey: ['names', 'merge-preview', first, second],
    queryFn: () => {
      reads += 1;
      return failure ? Promise.reject(failure) : Promise.resolve(preview);
    },
  }),
  mergeNames: (body: MergeRequest) => merge(body),
}));

const { NameMergeScreen } = await import('./NameMergeScreen');

const base = (): MergePreview => ({
  first: {
    nameId: 'n-late',
    recordNumber: 10005,
    nameType: 'Person',
    displayName: 'Carter, Mark',
    dateOfBirth: null,
    arrests: 1,
    citations: 0,
    filings: null,
    involvements: 2,
    nibrsSegments: 0,
    photos: 0,
    attachments: 0,
    detailRows: 1,
    protectionOrders: null,
    warrants: null,
  },
  second: {
    nameId: 'n-early',
    recordNumber: 10001,
    nameType: 'Person',
    displayName: 'Carter, Marcus',
    dateOfBirth: '1990-04-12T00:00:00',
    arrests: 3,
    citations: 1,
    filings: null,
    involvements: 0,
    nibrsSegments: 1,
    photos: 2,
    attachments: 0,
    detailRows: 4,
    protectionOrders: null,
    warrants: null,
  },
  fields: [
    {
      key: 'FirstName',
      label: 'First name',
      firstDisplay: 'Mark',
      secondDisplay: 'Marcus',
      firstIsEmpty: false,
      secondIsEmpty: false,
    },
    {
      key: 'EyeColor',
      label: 'Eye color',
      firstDisplay: 'Brown',
      secondDisplay: null,
      firstIsEmpty: false,
      secondIsEmpty: true,
    },
    {
      key: 'Ssn',
      label: 'SSN',
      firstDisplay: null,
      secondDisplay: '***-**-1234',
      firstIsEmpty: true,
      secondIsEmpty: false,
    },
  ],
  duplicateCandidateId: 'cand-1',
  score: 60,
  evidence: [
    { code: 'NAME_DOB', strength: 3, points: 60, description: 'Same last name, first name and date of birth' },
  ],
  problems: [],
  canMerge: true,
});

const result: MergeResult = {
  mergeId: 'm1',
  survivorRecordNumber: 10001,
  retiredRecordNumber: 10005,
  fieldsTaken: 1,
  detailRowsMoved: 1,
  reportLinksMoved: 3,
  photosMoved: 0,
  involvementsLeft: 1,
  contactsLeft: 0,
};

function mount(search: MergeSearch = { first: 10005, second: 10001 }) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const invalidate = vi.spyOn(client, 'invalidateQueries');
  const view = (s: MergeSearch) => (
    <QueryClientProvider client={client}>
      <NameMergeScreen search={s} />
    </QueryClientProvider>
  );
  const rendered = render(view(search));
  return { ...rendered, invalidate, show: (s: MergeSearch) => rendered.rerender(view(s)) };
}

const radio = (group: string, name: RegExp | string) =>
  within(screen.getByRole('radiogroup', { name: group })).getByRole('radio', { name });

beforeEach(() => {
  permissions = ['name.read', 'name.merge'];
  preview = base();
  failure = undefined;
  reads = 0;
  navigate.mockReset();
  merge.mockReset().mockResolvedValue(result);
});

describe('NameMergeScreen', () => {
  it('checks the two numbers before they go in the address', async () => {
    mount({});
    await userEvent.click(screen.getByRole('button', { name: 'Compare' }));
    expect(screen.getByRole('textbox', { name: /^Name record number/ })).toHaveAccessibleDescription(
      'Enter a name record number.',
    );
    expect(navigate).not.toHaveBeenCalled();
    await userEvent.type(screen.getByRole('textbox', { name: /^Name record number/ }), '10005');
    await userEvent.type(screen.getByRole('textbox', { name: /^Other record number/ }), '10001x');
    await userEvent.click(screen.getByRole('button', { name: 'Compare' }));
    expect(navigate).not.toHaveBeenCalled();
    await userEvent.clear(screen.getByRole('textbox', { name: /^Other record number/ }));
    await userEvent.type(screen.getByRole('textbox', { name: /^Other record number/ }), '10001');
    await userEvent.click(screen.getByRole('button', { name: 'Compare' }));
    expect(navigate).toHaveBeenCalledWith({ search: { first: 10005, second: 10001 } });
    expect(reads).toBe(0);
  });

  it('seeds the first number from a name and waits for the second', () => {
    mount({ first: 10005 });
    expect(screen.getByRole('textbox', { name: /^Name record number/ })).toHaveValue('10005');
    expect(screen.getByRole('textbox', { name: /^Other record number/ })).toHaveValue('');
    expect(reads).toBe(0);
  });

  it('shows both names, the older surviving, with the counts the server gives and the fields that differ', async () => {
    const { container } = mount();
    const survivor = await screen.findByRole('radio', { name: /Keep No\. 10001/ });
    expect(survivor).toBeChecked();
    expect(radio('Which record survives?', /Keep No\. 10005/)).not.toBeChecked();
    // Filings are withheld (null): never said as 0.
    expect(
      screen.getByText(
        /In your agency: 3 arrests, 1 citation, 0 report involvements, 1 NIBRS victim or offender\. 2 photos, 4 detail rows\./,
      ),
    ).toBeInTheDocument();
    for (const counts of container.querySelectorAll('[data-merge-counts]'))
      expect(counts).not.toHaveTextContent(/filing/);
    expect(screen.getByText('Same last name, first name and date of birth')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Why they may be the same (score 60)' })).toBeInTheDocument();
    // The survivor (second) keeps its own first name; its blank eye colour takes the other's; its SSN stays.
    expect(radio('First name', /No\. 10001\s*Marcus/)).toBeChecked();
    expect(radio('Eye color', /No\. 10005\s*Brown/)).toBeChecked();
    expect(radio('SSN', /No\. 10001\s*\*\*\*-\*\*-1234/)).toBeChecked();
    expect(screen.getByRole('button', { name: 'Merge No. 10005 into No. 10001' })).toBeEnabled();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('merges what was chosen, after a reason and a confirmation, and says what it did', async () => {
    const { invalidate } = mount();
    await screen.findByRole('radio', { name: /Keep No\. 10001/ });
    await userEvent.click(radio('First name', /No\. 10005\s*Mark/));
    await userEvent.click(screen.getByRole('button', { name: 'Merge No. 10005 into No. 10001' }));
    // No reason yet: said on the field, nothing asked or sent.
    expect(screen.getByRole('textbox', { name: /Reason for merging/ })).toHaveAccessibleDescription(
      expect.stringContaining('Give a reason for merging the names.') as string,
    );
    expect(screen.queryByRole('alertdialog')).toBeNull();
    await userEvent.type(screen.getByRole('textbox', { name: /Reason for merging/ }), ' Same SID and DOB. ');
    await userEvent.click(screen.getByRole('button', { name: 'Merge No. 10005 into No. 10001' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Merge names?' });
    expect(dialog).toHaveTextContent('Merge No. 10005 into No. 10001?');
    const readsBefore = reads;
    await userEvent.click(within(dialog).getByRole('button', { name: 'Merge' }));
    await waitFor(() =>
      expect(merge).toHaveBeenCalledWith({
        survivorNameId: 'n-early',
        retiredNameId: 'n-late',
        fieldsFromRetired: ['FirstName', 'EyeColor'],
        reason: 'Same SID and DOB.',
        duplicateCandidateId: 'cand-1',
      }),
    );
    expect(await screen.findByText('Names merged.')).toBeInTheDocument();
    expect(
      screen.getByText(
        'No. 10005 is now kept read only and leads to No. 10001. 3 report links, 1 detail row and 0 photos moved; 1 field was taken from No. 10005.',
      ),
    ).toBeInTheDocument();
    expect(screen.getByText(/1 report link stays on No\. 10005/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open No. 10001' })).toHaveAttribute('href', '/app/names/by-number/10001');
    expect(screen.getByRole('link', { name: 'Back to possible duplicates' })).toBeInTheDocument();
    await waitFor(() => expect(screen.getByText('Names merged.').closest('[tabindex="-1"]')).toHaveFocus());
    expect(invalidate).toHaveBeenCalledWith();
    // Everything else is read again once that is done, but not the two just merged: comparing them is an audited view.
    await invalidate.mock.results.at(-1)?.value;
    expect(reads).toBe(readsBefore);
  });

  it('starts a new survivor from its own defaults', async () => {
    mount();
    await screen.findByRole('radio', { name: /Keep No\. 10001/ });
    await userEvent.click(radio('First name', /No\. 10005\s*Mark/));
    await userEvent.click(radio('Which record survives?', /Keep No\. 10005/));
    expect(screen.getByRole('button', { name: 'Merge No. 10001 into No. 10005' })).toBeInTheDocument();
    expect(radio('First name', /No\. 10005\s*Mark/)).toBeChecked();
    expect(radio('Eye color', /No\. 10005\s*Brown/)).toBeChecked();
    // The new survivor has no SSN: it takes the other's.
    expect(radio('SSN', /No\. 10001/)).toBeChecked();
    await userEvent.type(screen.getByRole('textbox', { name: /Reason for merging/ }), 'Same person.');
    await userEvent.click(screen.getByRole('button', { name: 'Merge No. 10001 into No. 10005' }));
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Merge' }));
    await waitFor(() =>
      expect(merge).toHaveBeenCalledWith(
        expect.objectContaining({ survivorNameId: 'n-late', retiredNameId: 'n-early', fieldsFromRetired: ['Ssn'] }),
      ),
    );
  });

  it('says what stops the merge and holds the button', async () => {
    preview = {
      ...base(),
      problems: ['Name 10005 is being edited by another user. Try again when it is released.'],
      canMerge: false,
    };
    mount();
    expect(await screen.findByText(/is being edited by another user/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Merge No. 10005 into No. 10001' })).toBeDisabled();
  });

  it('says a refused merge as the server words it, and compares the two again', async () => {
    merge.mockRejectedValue(
      new ApiProblem(409, {
        status: 409,
        code: 'name.merge.concurrent',
        detail: 'One of the names changed while it was being merged. Try again.',
      }),
    );
    mount();
    await screen.findByRole('radio', { name: /Keep No\. 10001/ });
    const before = reads;
    await userEvent.type(screen.getByRole('textbox', { name: /Reason for merging/ }), 'Same person.');
    await userEvent.click(screen.getByRole('button', { name: 'Merge No. 10005 into No. 10001' }));
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Merge' }));
    expect(
      await screen.findByText('One of the names changed while it was being merged. Try again.'),
    ).toBeInTheDocument();
    await waitFor(() => expect(reads).toBeGreaterThan(before));
    expect(screen.queryByText('Names merged.')).toBeNull();
    // The confirmation closed while the button waited for the answer: the focus goes back to it.
    await waitFor(() => expect(screen.getByRole('button', { name: 'Merge No. 10005 into No. 10001' })).toHaveFocus());
  });

  it('reads a number typed with leading zeros as that number', async () => {
    mount();
    await screen.findByRole('radio', { name: /Keep No\. 10001/ });
    const first = screen.getByRole('textbox', { name: /Name record number/ });
    await userEvent.clear(first);
    await userEvent.type(first, '010005');
    expect(screen.getByRole('button', { name: 'Merge No. 10005 into No. 10001' })).toBeEnabled();
  });

  it('merges nothing while the numbers typed are not the two shown', async () => {
    mount();
    await screen.findByRole('radio', { name: /Keep No\. 10001/ });
    await userEvent.type(screen.getByRole('textbox', { name: /Reason for merging/ }), 'Same person.');
    const other = screen.getByRole('textbox', { name: /Other record number/ });
    await userEvent.clear(other);
    await userEvent.type(other, '10009');
    const button = screen.getByRole('button', { name: 'Merge No. 10005 into No. 10001' });
    expect(button).toBeDisabled();
    expect(button).toHaveAccessibleDescription(
      'The record numbers above are not the two shown here. Press Compare to compare them, or put back No. 10005 and No. 10001 to merge these.',
    );
    // Put back: the two shown can be merged again.
    await userEvent.clear(other);
    await userEvent.type(other, '10001');
    expect(button).toBeEnabled();
  });

  it('compares the same two afresh after a merge when Compare is pressed', async () => {
    mount();
    await screen.findByRole('radio', { name: /Keep No\. 10001/ });
    await userEvent.type(screen.getByRole('textbox', { name: /Reason for merging/ }), 'Same person.');
    await userEvent.click(screen.getByRole('button', { name: 'Merge No. 10005 into No. 10001' }));
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Merge' }));
    expect(await screen.findByText('Names merged.')).toBeInTheDocument();
    const before = reads;
    preview = { ...base(), problems: ['No. 10005 has been merged into No. 10001.'], canMerge: false };
    await userEvent.click(screen.getByRole('button', { name: 'Compare' }));
    expect(await screen.findByText('No. 10005 has been merged into No. 10001.')).toBeInTheDocument();
    expect(reads).toBeGreaterThan(before);
    expect(screen.queryByText('Names merged.')).toBeNull();
    // Nothing chosen or typed is carried over from the merge that was done.
    expect(screen.getByRole('textbox', { name: /Reason for merging/ })).toHaveValue('');
  });

  it('puts the server’s reason message on the field', async () => {
    merge.mockRejectedValue(
      new ApiProblem(400, {
        status: 400,
        code: 'validation',
        detail: 'One or more fields are not valid.',
        errors: { Reason: ['The reason is at most 500 characters.'] },
      }),
    );
    mount();
    await screen.findByRole('radio', { name: /Keep No\. 10001/ });
    await userEvent.type(screen.getByRole('textbox', { name: /Reason for merging/ }), 'Same person.');
    await userEvent.click(screen.getByRole('button', { name: 'Merge No. 10005 into No. 10001' }));
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Merge' }));
    await waitFor(() =>
      expect(screen.getByRole('textbox', { name: /Reason for merging/ })).toHaveAccessibleDescription(
        expect.stringContaining('The reason is at most 500 characters.') as string,
      ),
    );
  });

  it('says when a number is not a name in the jurisdiction', async () => {
    failure = new ApiProblem(404, {
      status: 404,
      code: 'not-found',
      detail: 'One of the record numbers is not a name.',
    });
    mount();
    expect(
      await screen.findByText('One of those numbers is not a name record in your jurisdiction.'),
    ).toBeInTheDocument();
  });

  // The server's own words, and nothing of either name: the two are never compared (roadmap 1.27).
  it('says that names hidden from the reviewer hold every merge', async () => {
    failure = new ApiProblem(422, {
      status: 422,
      code: 'name.merge.pseudonym',
      detail: "Some victims' names are hidden from you, and a merge could show whose they are.",
    });
    mount();
    expect(await screen.findByText('Could not compare the two names')).toBeInTheDocument();
    expect(screen.getByText(/^Some victims' names are hidden from you/)).toBeInTheDocument();
    expect(screen.queryByRole('radio')).toBeNull();
    expect(screen.queryByRole('button', { name: /^Merge/ })).toBeNull();
  });

  it('links the names only for a reader of names', async () => {
    mount();
    await screen.findByRole('radio', { name: /Keep No\. 10001/ });
    expect(screen.getByRole('link', { name: /Open No\. 10005/ })).toHaveAttribute('href', '/app/names/by-number/10005');
    expect(screen.getByRole('link', { name: 'Names' })).toBeInTheDocument();
  });

  it('offers no name links to a reviewer who cannot read names', async () => {
    permissions = ['name.merge'];
    mount();
    await screen.findByRole('radio', { name: /Keep No\. 10001/ });
    expect(screen.queryByRole('link', { name: /Open No\./ })).toBeNull();
    expect(screen.queryByRole('link', { name: 'Names' })).toBeNull();
    expect(screen.getByRole('link', { name: 'Possible duplicates' })).toBeInTheDocument();
  });

  it('starts afresh when the pair in the address changes', async () => {
    const { show } = mount();
    await screen.findByRole('radio', { name: /Keep No\. 10001/ });
    await userEvent.type(screen.getByRole('textbox', { name: /Reason for merging/ }), 'Same person.');
    show({ first: 10007, second: 10001 });
    expect(screen.getByRole('textbox', { name: /^Name record number/ })).toHaveValue('10007');
    await screen.findByRole('radio', { name: /Keep No\. 10001/ });
    expect(screen.getByRole('textbox', { name: /Reason for merging/ })).toHaveValue('');
  });
});
