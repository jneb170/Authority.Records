// The linked records (classic retirement B8c): what points at the name, each moved to another name with a reason; a
// withheld link named but never moved; the server's refusals on the fields they are about.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../../api/problems';
import { resetUnsavedChangesForTests, unsavedChanges } from '../../../components/useUnsavedGuard';
import type { NameLink } from './mergesApi';

const user = { userId: 'me', permissions: ['name.read', 'name.write', 'name.merge'] };
// The leave guard: what the form asks to block, and the router's answer (idle unless a test blocks a navigation).
const blocker = {
  shouldBlock: () => false,
  state: { status: 'idle' } as { status: string; proceed?: () => void; reset?: () => void },
};
vi.mock('@tanstack/react-router', () => ({
  useBlocker: ({ shouldBlockFn }: { shouldBlockFn: () => boolean }) => {
    blocker.shouldBlock = shouldBlockFn;
    return blocker.state;
  },
}));
vi.mock('../../../api/agency', () => ({
  useAgencySettings: () => ({ data: { hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' } } }),
}));
vi.mock('../../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
let links: NameLink[] = [];
let reads = 0;
const relinkNameRecord = vi.fn();
vi.mock('./mergesApi', async (original) => ({
  ...(await original<typeof import('./mergesApi')>()),
  nameLinksQuery: (id: string) => ({
    queryKey: ['names', 'links', id],
    queryFn: () => {
      reads += 1;
      return Promise.resolve(links);
    },
  }),
  relinkNameRecord: (...args: unknown[]) => relinkNameRecord(...args) as unknown,
}));
// The name index search and the new-name dialog are the Arrests track's (tested there): here each choice is a button.
let chosen = { id: 'name-9', label: 'Doe, John', recordNumber: 10009 };
vi.mock('../../arrests/ArresteePicker', () => ({
  NameSearch: ({
    id,
    label,
    onChoose,
    fieldError,
  }: {
    id: string;
    label: string;
    onChoose: (n: unknown) => void;
    fieldError?: string;
  }) => (
    <div>
      <button id={id} type="button" onClick={() => onChoose(chosen)}>
        {label}
      </button>
      {fieldError && <p>{fieldError}</p>}
    </div>
  ),
}));
vi.mock('../../arrests/NewNameDialog', () => ({
  NewNameDialog: ({ onChosen }: { onChosen: (n: { id: string; label: string }) => void }) => (
    <button type="button" onClick={() => onChosen({ id: 'new-1', label: 'Roe, Jane' })}>
      Create Roe, Jane
    </button>
  ),
}));
// The organization search is the profile's (tested there): here a choice is one button.
vi.mock('../profile/BusinessPicker', () => ({
  BusinessPicker: ({ id, label, onChoose }: { id: string; label: string; onChoose: (o: unknown) => void }) => (
    <button
      id={id}
      type="button"
      onClick={() =>
        onChoose({ id: 'org-2', name: 'Walmart Neighborhood Market', recordNumber: 10020, organizationType: null })
      }
    >
      {label}
    </button>
  ),
}));
const { NameLinks } = await import('./NameLinks');
const { emptyId } = await import('./mergesApi');

const arrest: NameLink = {
  recordType: 'Arrest',
  recordId: 'a1',
  description: 'Arrest 26-000123',
  url: '/app/arrests/by-number/10004',
  date: '2026-11-20T22:15:00',
  isFixed: false,
};
const citation: NameLink = {
  recordType: 'Citation',
  recordId: 'c1',
  description: 'Citation C-1001',
  url: '/app/citations/by-number/10001',
  date: null,
  isFixed: false,
};
const withheld: NameLink = {
  recordType: 'Withheld',
  recordId: emptyId,
  description: 'Withheld: a record you may not see this person on',
  url: '',
  date: null,
  isFixed: false,
};

function show({ isOrganization = false }: { isOrganization?: boolean } = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const invalidate = vi.spyOn(client, 'invalidateQueries');
  const result = render(
    <QueryClientProvider client={client}>
      <NameLinks nameId="n1" isOrganization={isOrganization} />
    </QueryClientProvider>,
  );
  return { ...result, invalidate };
}

/** Opens the move form and waits for it to take the focus, which it does a frame later: typing before would be lost. */
async function openMove(name: string | RegExp = /^Move to another name: Arrest/) {
  await userEvent.click(await screen.findByRole('button', { name }));
  const form = screen.getByRole('form');
  await waitFor(() => expect(form.querySelector('[id$="-search"]')).toHaveFocus());
  return form;
}

beforeEach(() => {
  resetUnsavedChangesForTests();
  blocker.state = { status: 'idle' };
  reads = 0;
  relinkNameRecord.mockReset();
  chosen = { id: 'name-9', label: 'Doe, John', recordNumber: 10009 };
  user.permissions = ['name.read', 'name.write', 'name.merge'];
});

describe('NameLinks', () => {
  it('says so when nothing points at the name', async () => {
    links = [];
    show();
    expect(
      await screen.findByText('None of your agency’s records that you may read point at this name.'),
    ).toBeInTheDocument();
  });

  it('lists each record with its link and date; a withheld one names no record and cannot be moved', async () => {
    links = [arrest, citation, withheld];
    const { container } = show();
    const card = await screen.findByRole('region', { name: 'Linked records' });
    const [a, c, w] = (await within(card).findAllByRole('listitem')) as [HTMLElement, HTMLElement, HTMLElement];
    expect(within(a).getByRole('link', { name: 'Arrest 26-000123' })).toHaveAttribute(
      'href',
      '/app/arrests/by-number/10004',
    );
    expect(a).toHaveTextContent('11/20/2026');
    expect(within(a).getByRole('button', { name: 'Move to another name: Arrest 26-000123' })).toBeInTheDocument();
    expect(within(c).getByRole('link', { name: 'Citation C-1001' })).toHaveAttribute(
      'href',
      '/app/citations/by-number/10001',
    );
    expect(c).toHaveTextContent('Not recorded');
    expect(within(w).queryByRole('link')).toBeNull();
    expect(within(w).queryByRole('button')).toBeNull();
    expect(w).toHaveTextContent('Withheld: a record you may not see this person on');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('moves a record with a reason, says where to, reads everything again and focuses the heading', async () => {
    links = [arrest, citation];
    relinkNameRecord.mockResolvedValue({ toRecordNumber: 10009 });
    const { container, invalidate } = show();
    await openMove('Move to another name: Arrest 26-000123');
    const form = screen.getByRole('form', { name: 'Move Arrest 26-000123 to another name' });
    // Neither the name nor the reason given: both said, nothing sent.
    await userEvent.click(within(form).getByRole('button', { name: 'Move' }));
    expect(within(form).getByText('Choose the name to move the record to.')).toBeInTheDocument();
    expect(within(form).getByText('Give a reason for moving the record.')).toBeInTheDocument();
    expect(relinkNameRecord).not.toHaveBeenCalled();
    await userEvent.click(within(form).getByRole('button', { name: 'Move to (a person in the name index)' }));
    expect(form).toHaveTextContent('Move to: Doe, John · No. 10009');
    await userEvent.type(within(form).getByRole('textbox', { name: /Reason/ }), 'Wrong John chosen.');
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(within(form).getByRole('button', { name: 'Move' }));
    expect(relinkNameRecord).toHaveBeenCalledWith(arrest, 'n1', 'name-9', 'Wrong John chosen.');
    expect(await screen.findByText('Arrest 26-000123 now points at name No. 10009.')).toBeInTheDocument();
    expect(screen.queryByRole('form')).toBeNull();
    expect(invalidate).toHaveBeenCalledWith();
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Linked records' })).toHaveFocus());
  });

  it("takes the focus, keeps the name screen's keys to itself, counts as unsaved, and gives the focus back", async () => {
    links = [arrest];
    relinkNameRecord.mockResolvedValue({ toRecordNumber: 10009 });
    // The name screen's own shortcuts listen on the window: none of them may see a key pressed in the form.
    const screenKeys = vi.fn();
    window.addEventListener('keydown', screenKeys);
    try {
      show();
      const open = await screen.findByRole('button', { name: /^Move to another name: Arrest/ });
      await userEvent.click(open);
      const form = screen.getByRole('form');
      const search = within(form).getByRole('button', { name: 'Move to (a person in the name index)' });
      await waitFor(() => expect(search).toHaveFocus());
      expect(unsavedChanges.any()).toBe(false);
      expect(blocker.shouldBlock()).toBe(false);
      await userEvent.type(within(form).getByRole('textbox'), 'Wrong John.');
      expect(unsavedChanges.any()).toBe(true);
      expect(blocker.shouldBlock()).toBe(true);
      // Escape (Release) and Alt+N (New) stop in the form; the reason stays.
      await userEvent.keyboard('{Escape}{Alt>}n{/Alt}');
      expect(screenKeys).not.toHaveBeenCalledWith(expect.objectContaining({ key: 'Escape' }));
      expect(screenKeys).not.toHaveBeenCalledWith(expect.objectContaining({ key: 'n', altKey: true }));
      expect(within(form).getByRole('textbox')).toHaveValue('Wrong John.');
      await userEvent.click(within(form).getByRole('button', { name: 'Cancel' }));
      expect(screen.queryByRole('form')).toBeNull();
      expect(unsavedChanges.any()).toBe(false);
      await waitFor(() => expect(screen.getByRole('button', { name: /^Move to another name: Arrest/ })).toHaveFocus());

      // Alt+S (Save) moves the record, not the name.
      const again = await openMove();
      await userEvent.click(within(again).getByRole('button', { name: 'Move to (a person in the name index)' }));
      await userEvent.type(within(again).getByRole('textbox'), 'Wrong John.');
      await userEvent.keyboard('{Alt>}s{/Alt}');
      await waitFor(() => expect(relinkNameRecord).toHaveBeenCalledWith(arrest, 'n1', 'name-9', 'Wrong John.'));
      expect(screenKeys).not.toHaveBeenCalledWith(expect.objectContaining({ key: 's', altKey: true }));
    } finally {
      window.removeEventListener('keydown', screenKeys);
    }
  });

  it('asks before leaving with a name chosen or a reason typed, and stays on Stay', async () => {
    links = [arrest];
    const proceed = vi.fn();
    const reset = vi.fn();
    show();
    await openMove();
    const form = screen.getByRole('form');
    // A navigation the guard held: the next render asks.
    blocker.state = { status: 'blocked', proceed, reset };
    await userEvent.type(within(form).getByRole('textbox'), 'W');
    const ask = await screen.findByRole('alertdialog', { name: 'Leave without moving the record?' });
    expect(ask).toHaveTextContent('Arrest 26-000123 has not been moved');
    await userEvent.click(within(ask).getByRole('button', { name: 'Stay' }));
    expect(reset).toHaveBeenCalled();
    expect(proceed).not.toHaveBeenCalled();
  });

  it('says a protection order, warrant or field contact move needs that area’s write permission instead of offering it', async () => {
    const order: NameLink = {
      recordType: 'ProtectionOrderParty',
      recordId: 'p1',
      description: 'Restrained person on protection order 50001',
      url: '/app/protection-orders/p1',
      date: null,
      isFixed: false,
    };
    const warrant: NameLink = {
      recordType: 'WarrantSubject',
      recordId: 'w1',
      description: 'Wanted person on warrant 60001',
      url: '/app/warrants/w1',
      date: null,
      isFixed: false,
    };
    const contact: NameLink = {
      recordType: 'FieldContactPerson',
      recordId: 'f1',
      description: 'Driver on field contact 70001',
      url: '/app/field-contacts/by-number/70001',
      date: null,
      isFixed: false,
    };
    links = [order, warrant, contact];
    const { unmount } = show();
    const [o, w, c] = (await screen.findAllByRole('listitem')) as [HTMLElement, HTMLElement, HTMLElement];
    expect(within(o).queryByRole('button')).toBeNull();
    expect(o).toHaveTextContent('Moving it to another name needs permission to change protection orders.');
    expect(within(w).queryByRole('button')).toBeNull();
    expect(w).toHaveTextContent('Moving it to another name needs permission to change warrants.');
    expect(within(c).getByRole('link')).toHaveAttribute('href', '/app/field-contacts/by-number/70001');
    expect(within(c).queryByRole('button')).toBeNull();
    expect(c).toHaveTextContent('Driver on field contact 70001');
    expect(c).toHaveTextContent('Moving it to another name needs permission to change field contacts.');
    unmount();
    user.permissions = [...user.permissions, 'protection-order.write', 'warrant.write', 'fieldcontact.write'];
    show();
    expect(await screen.findAllByRole('button', { name: /^Move to another name: / })).toHaveLength(3);
  });

  it('links whom evidence goes back to with the request, and moves it with custody', async () => {
    links = [
      {
        recordType: 'EvidenceRecipient',
        recordId: 'd1',
        description: 'Recipient on evidence disposition request 90001',
        url: '/app/evidence/dispositions/d1',
        date: null,
        isFixed: false,
      },
    ];
    const { unmount } = show();
    const row = await screen.findByRole('listitem');
    expect(row).toHaveTextContent('Recipient on evidence disposition request 90001');
    expect(within(row).getByRole('link')).toHaveAttribute('href', '/app/evidence/dispositions/d1');
    expect(within(row).queryByRole('button')).toBeNull();
    expect(row).toHaveTextContent(
      'Moving it to another name needs permission to change evidence disposition requests.',
    );
    unmount();
    user.permissions = [...user.permissions, 'evidence.custody'];
    show();
    expect(
      await screen.findByRole('button', {
        name: 'Move to another name: Recipient on evidence disposition request 90001',
      }),
    ).toBeVisible();
  });

  it('offers no move of a request that is done, which the server refuses whoever asks', async () => {
    user.permissions = [...user.permissions, 'evidence.custody'];
    links = [
      {
        recordType: 'EvidenceRecipient',
        recordId: 'd1',
        description: 'Recipient on evidence disposition request 90001',
        url: '/app/evidence/dispositions/d1',
        date: null,
        isFixed: true,
      },
    ];
    show();
    const row = await screen.findByRole('listitem');
    expect(row).toHaveTextContent('It says what was asked and done, so it can no longer be moved to another name.');
    expect(within(row).queryByRole('button')).toBeNull();
  });

  it("shows the domain's refusal of the name chosen beside the form, and a validation refusal naming no field", async () => {
    links = [arrest];
    relinkNameRecord.mockRejectedValueOnce(
      new ApiProblem(409, { status: 409, code: 'name.link.duplicate', detail: 'The report already lists that name.' }),
    );
    relinkNameRecord.mockRejectedValueOnce(
      new ApiProblem(400, { status: 400, code: 'validation', detail: 'Check the request.', errors: {} }),
    );
    show();
    const form = await openMove();
    await userEvent.click(within(form).getByRole('button', { name: /Move to/ }));
    await userEvent.type(within(form).getByRole('textbox'), 'Reason.');
    await userEvent.click(within(form).getByRole('button', { name: 'Move' }));
    // Only a validation error goes on a field (frontend-conventions): this one is a problem beside the form.
    expect(await within(form).findByRole('alert')).toHaveTextContent('The report already lists that name.');
    await userEvent.click(within(form).getByRole('button', { name: 'Move' }));
    expect(await within(form).findByRole('alert')).toHaveTextContent('Check the request.');
  });

  it('refuses this same name, and takes a name created from the form', async () => {
    links = [arrest];
    chosen = { id: 'n1', label: 'Carter, Marcus', recordNumber: 10000 };
    relinkNameRecord.mockResolvedValue({ toRecordNumber: 10050 });
    show();
    await openMove();
    const form = screen.getByRole('form');
    await userEvent.click(within(form).getByRole('button', { name: /Move to/ }));
    expect(within(form).getByText('Choose a different name from this one.')).toBeInTheDocument();
    expect(form).not.toHaveTextContent('Move to: Carter');
    await userEvent.click(within(form).getByRole('button', { name: 'New name…' }));
    await userEvent.click(screen.getByRole('button', { name: 'Create Roe, Jane' }));
    expect(form).toHaveTextContent('Move to: Roe, Jane');
    await userEvent.type(within(form).getByRole('textbox'), 'Not him.');
    await userEvent.click(within(form).getByRole('button', { name: 'Move' }));
    expect(relinkNameRecord).toHaveBeenCalledWith(arrest, 'n1', 'new-1', 'Not him.');
  });

  it('offers no new name without name.write', async () => {
    links = [arrest];
    user.permissions = ['name.read', 'name.merge'];
    show();
    await openMove();
    expect(screen.queryByRole('button', { name: 'New name…' })).toBeNull();
  });

  it("puts the server's refusals on their fields, shows any other, and Cancel closes the form", async () => {
    links = [arrest];
    relinkNameRecord.mockRejectedValueOnce(
      new ApiProblem(400, {
        status: 400,
        code: 'validation',
        errors: { toNameId: ['Choose a different name to move the record to.'] },
      }),
    );
    relinkNameRecord.mockRejectedValueOnce(
      new ApiProblem(403, { status: 403, code: 'forbidden', detail: 'You need protection-order.write.' }),
    );
    show();
    await openMove();
    const form = screen.getByRole('form');
    await userEvent.click(within(form).getByRole('button', { name: /Move to/ }));
    await userEvent.type(within(form).getByRole('textbox'), 'Reason.');
    await userEvent.click(within(form).getByRole('button', { name: 'Move' }));
    expect(await within(form).findByText('Choose a different name to move the record to.')).toBeInTheDocument();
    await userEvent.click(within(form).getByRole('button', { name: 'Move' }));
    expect(await within(form).findByText('You need protection-order.write.')).toBeInTheDocument();
    await userEvent.click(within(form).getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('form')).toBeNull();
    expect(reads).toBe(1);
  });

  it("moves an organization's NIBRS victim link only to another organization, and offers no new person", async () => {
    const victim: NameLink = {
      recordType: 'IncidentVictim',
      recordId: 'v1',
      description: 'NIBRS victim 001 on incident 26-004512',
      url: '/app/incidents/by-number/10003#sec-nibrs',
      date: null,
      isFixed: false,
    };
    links = [victim, citation];
    relinkNameRecord.mockResolvedValue({ toRecordNumber: 10020 });
    show({ isOrganization: true });
    const form = await openMove(/^Move to another name: NIBRS victim/);
    expect(within(form).queryByRole('button', { name: 'New name…' })).toBeNull();
    await userEvent.click(within(form).getByRole('button', { name: 'Move to (an organization in the name index)' }));
    expect(form).toHaveTextContent('Move to: Walmart Neighborhood Market · No. 10020');
    await userEvent.type(within(form).getByRole('textbox', { name: /Reason/ }), 'The other store.');
    await userEvent.click(within(form).getByRole('button', { name: 'Move' }));
    expect(relinkNameRecord).toHaveBeenCalledWith(victim, 'n1', 'org-2', 'The other store.');
    await screen.findByText('NIBRS victim 001 on incident 26-004512 now points at name No. 10020.');

    // Its other links keep the name search they had.
    const other = await openMove(/^Move to another name: Citation/);
    expect(within(other).getByRole('button', { name: 'Move to (a person in the name index)' })).toBeInTheDocument();
  });
});
