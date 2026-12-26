// Finding a contact by a person, a plate or a place (D21, D22): what is typed is sent in the body and never in the address, each
// search is sent once and only when it is asked for, and nobody is asked for what they may not look up by.
import { act, fireEvent, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { contactOptions } from './testData';
import { listItem, openScreens, pageOf, refusal, resetServer, sentTo, server } from './testScreens';

vi.mock('../../routes/base', async () => ({ signedInRoute: (await import('./testScreens')).testRoot }));
vi.mock('../../auth/session', async () => (await import('./testScreens')).fakeSession);
vi.mock('../../api/agency', async () => (await import('./testScreens')).fakeAgency);
vi.mock('../../api/client', async (original) => {
  const { fakeApi, fakeUnwrap } = await import('./testScreens');
  return { ...(await original<typeof import('../../api/client')>()), api: fakeApi, unwrap: fakeUnwrap };
});

const everyRead = ['fieldcontact.read', 'name.read', 'location.read'];
const search = 'POST /field-contacts/search';
const press = () => userEvent.click(screen.getByRole('button', { name: 'Search' }));
/** The options, which say whether a purpose is asked for, are in. */
const ready = () => waitFor(() => expect(screen.getByRole('button', { name: 'Search' })).toBeEnabled());

beforeEach(() => {
  resetServer();
  server.permissions = everyRead;
  server.answers[search] = pageOf([listItem(70000)]);
});

describe('finding a field contact', () => {
  it('sends what was typed in the body, keeps it out of the address, and lists one person a row', async () => {
    const { router, container } = await openScreens('/field-contacts/search');
    await userEvent.type(await screen.findByLabelText('Person'), ' Doe, Jo ');
    await userEvent.type(screen.getByLabelText('Plate'), 'BX?45*');
    await ready();
    await press();
    expect(await screen.findByText('70000')).toBeInTheDocument();
    expect(sentTo('/search')).toHaveLength(1);
    expect(sentTo('/search')[0]?.body).toMatchObject({
      name: 'Doe, Jo',
      platePattern: 'BX?45*',
      addressContains: null,
      purpose: null,
      pageNumber: 1,
      pageSize: 50,
    });
    expect(router.state.location.href).toBe('/field-contacts/search');
    expect(screen.getByText('Doe, Jo')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('asks for a person, a plate or a place, since the days alone are the list’s filter', async () => {
    await openScreens('/field-contacts/search');
    await ready();
    await press();
    expect(await screen.findByText(/Enter a person, a plate or a place/)).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Plate state'), 'TX');
    await press();
    expect(await screen.findByText('Enter the plate with its state.')).toBeInTheDocument();
    expect(sentTo('/search')).toEqual([]);
  });

  it('asks nobody for what they may not look up by', async () => {
    server.permissions = ['fieldcontact.read'];
    await openScreens('/field-contacts/search');
    expect(await screen.findByLabelText('Plate')).toBeInTheDocument();
    for (const label of ['Person', 'Date of birth', 'Place']) expect(screen.queryByLabelText(label)).toBeNull();
    await ready();
    await press();
    expect(await screen.findByText(/Enter a person or a plate/)).toBeInTheDocument();
  });

  it('asks for a purpose only where the agency does, and sends none without it', async () => {
    const without = await openScreens('/field-contacts/search');
    await ready();
    expect(screen.queryByLabelText(/Purpose/)).toBeNull();
    without.unmount();

    server.options = { ...contactOptions(), searchPurposeRequired: true };
    await openScreens('/field-contacts/search');
    await userEvent.type(await screen.findByLabelText('Person'), 'Doe');
    const purpose = await screen.findByLabelText(/Purpose of the search/);
    await press();
    expect(await screen.findByText('Say what the search is for.')).toBeInTheDocument();
    expect(sentTo('/search')).toEqual([]);
    await userEvent.type(purpose, 'Burglary 26-004512');
    await press();
    await waitFor(() => expect(sentTo('/search')).toHaveLength(1));
    expect(sentTo('/search')[0]?.body).toMatchObject({ purpose: 'Burglary 26-004512' });
  });

  it('keeps its form, whatever the order it was filled in', async () => {
    await openScreens('/field-contacts/search');
    await userEvent.type(await screen.findByLabelText('Plate'), 'ABC1');
    await userEvent.type(screen.getByLabelText('Person'), 'Doe');
    await ready();
    const button = screen.getByRole('button', { name: 'Search' });
    await press();
    await screen.findByText('70000');
    expect(button).toBeInTheDocument();
  });

  it('refuses a year of more than four figures, which it could not read back', async () => {
    await openScreens('/field-contacts/search');
    fireEvent.change(await screen.findByLabelText('Date of birth'), { target: { value: '19855-01-01' } });
    await ready();
    await press();
    expect(await screen.findByText('Enter the year in four figures.')).toBeInTheDocument();
    expect(sentTo('/search')).toEqual([]);
  });

  it('says what the server refused on the field it refused', async () => {
    server.answers[search] = refusal(400, 'validation', 'Check the search.', {
      PlatePattern: ['Give at least two letters or figures of the plate.'],
    });
    await openScreens('/field-contacts/search');
    await userEvent.type(await screen.findByLabelText('Plate'), '*');
    await ready();
    await press();
    expect(await screen.findByText('Give at least two letters or figures of the plate.')).toBeInTheDocument();
    expect(screen.getByLabelText('Plate')).toHaveAttribute('aria-invalid', 'true');
    await waitFor(() => expect(screen.getByLabelText('Plate')).toHaveFocus());
    // Only a search that was sent is said to have found nothing.
    expect(screen.queryByText(/No field contact that you can open/)).toBeNull();
  });

  it('asks for the purpose once the server says that the agency wants one', async () => {
    server.answers[search] = () => {
      server.options = { ...contactOptions(), searchPurposeRequired: true };
      return refusal(400, 'validation', 'Check the search.', { Purpose: ['Say what the search is for.'] });
    };
    await openScreens('/field-contacts/search');
    await userEvent.type(await screen.findByLabelText('Person'), 'Doe');
    await ready();
    await press();
    expect(await screen.findByText('Say what the search is for.')).toBeInTheDocument();
    expect(await screen.findByLabelText(/Purpose of the search/)).toHaveAttribute('aria-invalid', 'true');
    expect(sentTo('/search')).toHaveLength(1);
  });

  it('comes back with its results, and with its words when they are gone, without searching again', async () => {
    const { router, client } = await openScreens('/field-contacts/search');
    await userEvent.type(await screen.findByLabelText('Person'), 'Doe');
    await ready();
    await press();
    await screen.findByText('70000');
    await act(() => router.navigate({ to: '/field-contacts/retention' } as never));
    await act(async () => {
      router.history.back();
      await Promise.resolve();
    });
    expect(await screen.findByText('70000')).toBeInTheDocument();
    expect(screen.getByLabelText('Person')).toHaveValue('Doe');

    await act(() => router.navigate({ to: '/field-contacts/retention' } as never));
    client.removeQueries({ queryKey: ['field-contacts', 'search'] });
    await act(async () => {
      router.history.back();
      await Promise.resolve();
    });
    expect(await screen.findByText('Press Search to see what fits now.')).toBeInTheDocument();
    expect(sentTo('/search')).toHaveLength(1);
  });

  it('sends the next page as a search of its own, for the same words', async () => {
    server.answers[search] = pageOf([listItem(70000)], 120);
    const { router } = await openScreens('/field-contacts/search');
    await userEvent.type(await screen.findByLabelText('Person'), 'Doe');
    await ready();
    await press();
    await screen.findByText('70000');
    let answer = () => {};
    server.answers[search] = () =>
      new Promise((resolve) => {
        answer = () => resolve(pageOf([listItem(70051)], 120, 2));
      });
    await userEvent.click(screen.getByRole('button', { name: /Next page/ }));
    // The page it leaves stays, with the button that was pressed, until the next one is there.
    await waitFor(() => expect(sentTo('/search')).toHaveLength(2));
    expect(screen.getByRole('button', { name: /Next page/ })).toHaveFocus();
    await act(async () => {
      answer();
      await Promise.resolve();
    });
    expect(await screen.findByText('70051')).toBeInTheDocument();
    expect(sentTo('/search').map((s) => s.body)).toMatchObject([
      { name: 'Doe', pageNumber: 1 },
      { name: 'Doe', pageNumber: 2 },
    ]);
    expect(router.state.location.href).toBe('/field-contacts/search?page=2');
  });

  it('never shows one page’s rows for another that is no longer in memory', async () => {
    server.answers[search] = (s: { body?: unknown }) =>
      (s.body as { pageNumber: number }).pageNumber === 2
        ? pageOf([listItem(70051)], 120, 2)
        : pageOf([listItem(70000)], 120);
    const { router, client } = await openScreens('/field-contacts/search');
    await userEvent.type(await screen.findByLabelText('Person'), 'Doe');
    await ready();
    await press();
    await screen.findByText('70000');
    await userEvent.click(screen.getByRole('button', { name: /Next page/ }));
    await screen.findByText('70051');
    client.removeQueries({
      queryKey: ['field-contacts', 'search'],
      predicate: (q) => q.queryKey[3] === 1,
    });
    await act(async () => {
      router.history.back();
      await Promise.resolve();
    });
    expect(await screen.findByText('Press Search to see what fits now.')).toBeInTheDocument();
    expect(screen.queryByText('70051')).toBeNull();
    expect(sentTo('/search')).toHaveLength(2);
  });

  it('drops typed text from an address, and opens for no one who may not read contacts', async () => {
    const { router, unmount } = await openScreens('/field-contacts/search?name=Doe&page=2');
    expect(await screen.findByLabelText('Person')).toHaveValue('');
    expect(router.state.location.href).toBe('/field-contacts/search?page=2');
    unmount();
    server.permissions = ['name.read'];
    await openScreens('/field-contacts/search');
    expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
    expect(sentTo('/search')).toEqual([]);
  });
});
