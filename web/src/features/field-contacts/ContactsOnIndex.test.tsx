// A person's, a vehicle's and a place's field contacts on their own pages (D9, D22): short, one person a line, nothing asked for
// without the permissions, and what a pseudonym hides said without being listed.
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import {
  contactWithheld,
  FieldContactsOnLocation,
  FieldContactsOnName,
  FieldContactsOnVehicle,
} from './ContactsOnIndex';
import { listItem, openPart, pageOf, resetServer, sentTo, server } from './testScreens';

vi.mock('../../auth/session', async () => (await import('./testScreens')).fakeSession);
vi.mock('../../api/agency', async () => (await import('./testScreens')).fakeAgency);
vi.mock('../../api/client', async (original) => {
  const { fakeApi, fakeUnwrap } = await import('./testScreens');
  return { ...(await original<typeof import('../../api/client')>()), api: fakeApi, unwrap: fakeUnwrap };
});

const onName = 'GET /names/n1/field-contacts';

beforeEach(() => {
  resetServer();
  server.permissions = ['fieldcontact.read', 'name.read', 'vehicle.read', 'location.read'];
});

it('a person’s page says when, why and their part, and nobody’s name', async () => {
  server.answers[onName] = { contacts: pageOf([listItem(70000)], 1, 1, 5), withheld: false };
  const { container } = openPart(<FieldContactsOnName nameId="n1" />);
  expect(await screen.findByRole('heading', { name: 'Field contacts (1)' })).toBeInTheDocument();
  expect(screen.getByText('Person contacted')).toBeInTheDocument();
  expect(screen.queryByText(/Doe, Jo/)).toBeNull();
  expect(screen.getByRole('link', { name: /Field contact 70000/ })).toHaveAttribute('href', '/field-contacts/c70000');
  expect((await axe(container)).violations).toEqual([]);
});

it('a vehicle’s and a place’s page name the one person the server gives', async () => {
  server.answers['GET /vehicles/v1/field-contacts'] = pageOf([listItem(70003)], 1, 1, 5);
  server.answers['GET /locations/l1/field-contacts'] = pageOf([listItem(70003)], 1, 1, 5);
  const vehicle = openPart(<FieldContactsOnVehicle vehicleId="v1" />);
  expect(await screen.findByText('Doe, Jo')).toBeInTheDocument();
  expect(screen.getByText('1 Main St')).toBeInTheDocument();
  vehicle.unmount();
  openPart(<FieldContactsOnLocation locationId="l1" />);
  expect(await screen.findByText('Doe, Jo')).toBeInTheDocument();
  // The place's own page does not say its address on each line.
  expect(screen.queryByText('1 Main St')).toBeNull();
});

it('says that something is withheld, and not that there is none', async () => {
  server.answers[onName] = { contacts: pageOf([], 0, 1, 5), withheld: true };
  openPart(<FieldContactsOnName nameId="n1" />);
  expect(await screen.findByText(contactWithheld)).toBeInTheDocument();
  expect(screen.queryByText('None that you can open.')).toBeNull();
});

it('shows five, and the older ones a press away', async () => {
  const items = [1, 2, 3, 4, 5].map((n) => listItem(70000 + n));
  server.answers[onName] = { contacts: pageOf(items, 7, 1, 5), withheld: false };
  openPart(<FieldContactsOnName nameId="n1" />);
  expect(await screen.findByText('1–5 of 7')).toBeInTheDocument();
  server.answers[onName] = { contacts: pageOf([listItem(70006)], 7, 2, 5), withheld: false };
  await userEvent.click(screen.getByRole('button', { name: 'Older field contacts' }));
  expect(await screen.findByRole('link', { name: /70006/ })).toBeInTheDocument();
  // The button pressed is switched off on the last page: the focus stays in the section.
  expect(screen.getByRole('button', { name: 'Older field contacts' })).toBeDisabled();
  expect(screen.getByRole('heading', { name: 'Field contacts (7)' })).toHaveFocus();
  expect(sentTo(onName).map((s) => s.query)).toEqual([
    { pageNumber: 1, pageSize: 5 },
    { pageNumber: 2, pageSize: 5 },
  ]);
});

it.each([
  ['without fieldcontact.read', ['name.read']],
  ['without the names', ['fieldcontact.read']],
])('shows nothing and asks nothing %s', async (_, permissions) => {
  server.permissions = permissions;
  const { container } = openPart(
    <>
      <p>Page</p>
      <FieldContactsOnName nameId="n1" />
    </>,
  );
  await waitFor(() => expect(container).toHaveTextContent('Page'));
  expect(screen.queryByRole('heading')).toBeNull();
  expect(server.sent).toEqual([]);
});

it('a merged name has none of its own', async () => {
  const { container } = openPart(
    <>
      <p>Page</p>
      <FieldContactsOnName nameId="n1" merged />
    </>,
  );
  await waitFor(() => expect(container).toHaveTextContent('Page'));
  expect(server.sent).toEqual([]);
});
