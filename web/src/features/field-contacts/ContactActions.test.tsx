// A contact's steps from its page: the server says which are offered (its `steps`), and each that needs the lock takes it
// and lets it go.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { ApiProblem } from '../../api/problems';
import type { FieldContact } from './api';
import { vehicleNotShown } from './labels';
import { contact, contactOptions } from './testData';

const sent = vi.hoisted(() => [] as string[]);
const answers = vi.hoisted(() => ({ submit: undefined as unknown }));

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={`/app${to}`}>{children}</a>,
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({
    userId: 'me',
    permissions: ['name.read', 'vehicle.read', 'incident.read', 'arrest.read', 'citation.read'],
  }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/client', async (original) => {
  const call = (method: string) => (url: string, init?: { body?: unknown }) => {
    const step = url.replace('/api/v1/field-contacts/{id}', '') || '/';
    sent.push(`${method} ${step}${init?.body ? ` ${JSON.stringify(init.body)}` : ''}`);
    if (step === '/submit' && answers.submit) throw answers.submit;
    return Promise.resolve({});
  };
  return {
    ...(await original<typeof import('../../api/client')>()),
    unwrap: async (f: () => unknown) => await f(),
    api: { GET: call('GET'), POST: call('POST'), PUT: call('PUT'), DELETE: call('DELETE') },
  };
});

const { ContactActions, ContactLinks } = await import('./ContactActions');
const { ContactPeople, ContactVehicles, ContactFacts, StopDataCard } = await import('./contactSections');

const show = (ui: ReactNode) => render(<QueryClientProvider client={new QueryClient()}>{ui}</QueryClientProvider>);
const actions = (change: Partial<FieldContact>) => show(<ContactActions contact={contact(change)} />);
const steps = (s: Record<string, unknown>) => s as unknown as FieldContact['steps'];

beforeEach(() => {
  sent.length = 0;
  answers.submit = undefined;
});

describe('the steps offered', () => {
  it('are those the server allows, and no others', () => {
    const none = actions({ steps: steps({}) });
    expect(screen.queryByRole('button')).toBeNull();
    none.unmount();
    actions({ steps: steps({ review: true, return: true }) });
    expect(screen.getAllByRole('button').map((b) => b.textContent)).toEqual([
      'Mark reviewed',
      'Return to the officer…',
    ]);
  });

  it('takes the lock for a submit and lets it go, also when the submit is refused', async () => {
    const first = actions({ steps: steps({ submit: true }) });
    await userEvent.click(screen.getByRole('button', { name: 'Submit' }));
    expect(await screen.findByText('Submitted.')).toBeInTheDocument();
    expect(sent).toEqual(['POST /lock', 'POST /submit {"expectedVersion":"v1"}', 'DELETE /lock']);
    first.unmount();

    sent.length = 0;
    answers.submit = new ApiProblem(409, {
      status: 409,
      code: 'field-contact.incomplete',
      detail: 'Not complete yet.',
    });
    actions({ steps: steps({ submit: true }) });
    await userEvent.click(screen.getByRole('button', { name: 'Submit' }));
    expect(await screen.findByText(/Not complete yet\./)).toBeInTheDocument();
    expect(sent.at(-1)).toBe('DELETE /lock');
  });

  it('leaves this user’s own lock from another tab as it was', async () => {
    actions({ steps: steps({ submit: true }), isLocked: true, lockedByUserId: 'me' });
    await userEvent.click(screen.getByRole('button', { name: 'Submit' }));
    await screen.findByText('Submitted.');
    expect(sent).not.toContain('DELETE /lock');
  });

  it('asks why before it returns or deletes, and deletes without the lock', async () => {
    actions({ steps: steps({ return: true, delete: true }) });
    await userEvent.click(screen.getByRole('button', { name: 'Delete…' }));
    const dialog = screen.getByRole('alertdialog', { name: 'Delete this field contact?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    expect(dialog).toHaveTextContent('Say why it is deleted.');
    expect(sent).toEqual([]);
    await userEvent.type(within(dialog).getByRole('textbox'), 'Entered twice');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(sent).toEqual(['DELETE / {"reason":"Entered twice"}']));
  });
});

describe('taking a report off a contact that nothing else keeps', () => {
  const link = (n: number, isDeleted = false) => ({
    recordType: 'Incident',
    recordId: `i${n}`,
    recordNumber: n,
    number: `26-${n}`,
    heldByPseudonym: false,
    isDeleted,
  });
  const past = { periodEndsOn: '2026-06-30', periodIsPast: true, isExpired: false, keptOtherwise: true, holds: [] };
  const ask = async (links: object[], retention: object | null, press: string) => {
    const view = show(
      <ContactLinks
        stopData={null}
        contact={contact({
          links: links as never,
          retention: retention as never,
          steps: steps({ linkIncident: { allowed: true, needsReason: false } }),
        })}
      />,
    );
    await userEvent.click(screen.getByRole('button', { name: `Unlink incident ${press}` }));
    const words = (await screen.findByRole('alertdialog')).textContent;
    view.unmount();
    return words;
  };

  it('says that it may leave every list, as far as the reader may know', async () => {
    expect(await ask([link(1)], past, '26-1')).toMatch(/Its retention period is past/);
    expect(await ask([link(1)], null, '26-1')).toMatch(/older than your agency keeps them/);
  });

  it('says nothing of it while another report, a hold or the period keeps it, or for a deleted report', async () => {
    const nothing = /Neither record changes otherwise/;
    expect(await ask([link(1), link(2)], past, '26-1')).toMatch(nothing);
    expect(await ask([link(1)], { ...past, holds: [{ isInForce: true }] }, '26-1')).toMatch(nothing);
    expect(await ask([link(1)], { ...past, periodIsPast: false }, '26-1')).toMatch(nothing);
    expect(await ask([link(1), link(2, true)], past, '26-2')).toMatch(nothing);
  });
});

it('does not offer to unlink an incident whose protected victim is on the contact', () => {
  const link = { recordType: 'Incident', recordId: 'i1', recordNumber: 1, number: '26-1' };
  const page = (heldByPseudonym: boolean) =>
    show(
      <ContactLinks
        stopData={null}
        contact={contact({
          links: [{ ...link, heldByPseudonym }] as never,
          steps: steps({ linkIncident: { allowed: true, needsReason: false } }),
        })}
      />,
    );
  const free = page(false);
  expect(screen.getByRole('button', { name: 'Unlink incident 26-1' })).toBeInTheDocument();
  free.unmount();
  page(true);
  expect(screen.queryByRole('button', { name: /^Unlink/ })).toBeNull();
  expect(screen.getByText('Kept: it protects someone’s name or details.')).toBeInTheDocument();
});

it('offers to link only the reports a stop’s result agrees with', async () => {
  const allowed = { allowed: true, needsReason: false };
  const kindsOffered = async (result: string | null) => {
    const { unmount } = show(
      <ContactLinks
        stopData={contactOptions().stopData ?? null}
        contact={contact({
          kind: 'MotorVehicleStop',
          stopData: { answers: { result }, textWithheld: false } as never,
          steps: steps({ linkIncident: allowed, linkCitationOrArrest: allowed }),
        })}
      />,
    );
    await userEvent.click(screen.getByRole('button', { name: 'Link a report…' }));
    await userEvent.click(screen.getByRole('button', { name: /Kind of report/ }));
    const offered = screen.getAllByRole('option').map((o) => o.textContent);
    unmount();
    return offered;
  };
  expect(await kindsOffered('CITE')).toEqual(['Citation', 'Incident']);
  expect(await kindsOffered('WARN')).toEqual(['Incident']);
  expect(await kindsOffered(null)).toEqual(['Citation', 'Arrest', 'Incident']);
});

describe('what a contact says', () => {
  const clock = { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' } as never;

  it('names each person by themselves, and one who is withheld without a link to their record', () => {
    show(
      <ContactPeople
        mayOpen
        options={contactOptions()}
        contact={contact({
          persons: [
            { lineId: 'p1', nameId: 'n1', role: 'Contacted', snapshot: { displayName: 'Doe, Jo' }, age: 30 },
            { lineId: 'p2', nameId: 'n2', role: 'Companion', nameWithheld: true, pseudonym: 'Victim 1' },
            {
              lineId: 'p3',
              role: 'Companion',
              estimatedAgeLow: 20,
              estimatedAgeHigh: 25,
              descriptionAtTime: 'Red cap',
            },
          ] as never,
        })}
      />,
    );
    const people = screen.getAllByRole('group');
    expect(people).toHaveLength(3);
    expect(within(people[0] as HTMLElement).getByRole('link', { name: 'Doe, Jo' })).toBeInTheDocument();
    expect(people[1]).toHaveTextContent('Victim 1');
    expect(within(people[1] as HTMLElement).queryByRole('link')).toBeNull();
    expect(people[2]).toHaveTextContent('Unidentified');
    expect(people[2]).toHaveTextContent('About 20 to 25');
  });

  it('tells a vehicle by what is known of it', () => {
    show(
      <ContactVehicles
        mayOpen
        contact={contact({ vehicles: [{ lineId: 'v1', plateNumber: 'ABC123', plateStateCode: 'TX' }] as never })}
      />,
    );
    expect(screen.getByRole('listitem')).toHaveTextContent(/^ABC123 TX$/);
  });

  it('says that a protected victim’s vehicle is withheld, with what it looks like and no link', () => {
    show(
      <ContactVehicles
        mayOpen
        contact={contact({
          vehicles: [
            {
              lineId: 'v1',
              vehicleWithheld: true,
              vehicleHidden: true,
              snapshot: { modelYear: 2003, make: 'Honda', model: 'Accord' },
            },
          ] as never,
        })}
      />,
    );
    const line = screen.getByRole('listitem');
    expect(line).toHaveTextContent('2003 Honda Accord');
    expect(line).toHaveTextContent(vehicleNotShown);
    expect(within(line).queryByRole('link')).toBeNull();
  });

  it('says a stop’s basis is the linked citation’s, and nobody else’s is', () => {
    const facts = (change: Partial<FieldContact>) =>
      show(
        <ContactFacts contact={contact({ legalBasis: null, ...change })} options={contactOptions()} clock={clock} />,
      );
    const links = [{ recordType: 'Citation', recordId: 'c' }] as never;
    const stop = facts({ kind: 'MotorVehicleStop', links });
    expect(screen.getByText('Stated by the linked citation.')).toBeInTheDocument();
    stop.unmount();
    facts({ kind: 'Detention', links });
    expect(screen.queryByText('Stated by the linked citation.')).toBeNull();
  });

  it('shows no stop data where the state asks none, nor on a contact that is no stop', () => {
    const stop = contact({ kind: 'MotorVehicleStop' });
    const { container, unmount } = show(<StopDataCard contact={stop} options={null} />);
    expect(container).toBeEmptyDOMElement();
    unmount();
    const other = show(<StopDataCard contact={contact()} options={contactOptions().stopData ?? null} />);
    expect(other.container).toBeEmptyDOMElement();
  });
});
