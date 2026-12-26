// The location editor with the record lock replaced by one the test drives, as in NameEditor.test.tsx: a newer read
// that lands while the user edits, and Delete while editing. The router, the session, the map and the API are replaced.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { LockMode } from '../../locks/useRecordLock';
import type { Location } from './api';

const settings = {
  agencyId: 'a',
  agencyName: 'Demo',
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  lockTimeoutSeconds: 600,
  narrativeLockTimeoutSeconds: 600,
  hotkeys: { new: 'Alt+N', modify: 'Alt+M', save: 'Alt+S', release: 'Alt+R' },
};
const user = { userId: 'me', permissions: ['location.read', 'location.write', 'location.delete', 'records.read'] };
// The leave guard the screen asked for, last render.
const blocker: { shouldBlock: () => boolean } = { shouldBlock: () => false };
// What happened, in order: lock steps and API calls.
const steps: string[] = [];
let record: Location;
// While set, a read of the record waits for it: the re-read after a save on a slow connection.
let readHeld: Promise<void> | undefined;

const saveLocation = vi.fn();
const findMatches = vi.fn();
const deleteLocation = vi.fn();
const verifyLocation = vi.fn();
const navigate = vi.fn(() => Promise.resolve());

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/locations">{children}</a>,
  useBlocker: ({ shouldBlockFn }: { shouldBlockFn: () => boolean }) => {
    blocker.shouldBlock = shouldBlockFn;
    return { status: 'idle' };
  },
  useNavigate: () => navigate,
  useRouterState: () => undefined,
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));
// The files card is the shared section's, tested on its own (components/AttachmentsSection.test.tsx).
vi.mock('../../components/AttachmentsSection', () => ({
  AttachmentsSection: ({ owner }: { owner: { route: string; id: string; isEditing: boolean } }) => (
    <p>
      Files of {owner.route} {owner.id}, {owner.isEditing ? 'changeable' : 'read only'}
    </p>
  ),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('./map/LocationMap', () => ({ LocationMapSection: () => null }));
vi.mock('../../locks/useRecordLock', async () => {
  const { useState } = await import('react');
  return {
    useRecordLock: () => {
      const [mode, setMode] = useState<LockMode>('view');
      return {
        mode,
        secondsLeft: 600,
        expiring: false,
        problem: undefined,
        takenOver: undefined,
        startEditing: () => {
          steps.push('lock');
          setMode('editing');
          return Promise.resolve(true);
        },
        stopEditing: () => {
          steps.push('release');
          setMode('view');
          return Promise.resolve();
        },
        noteActivity: () => {},
        keepEditing: () => Promise.resolve(),
        markReleased: () => setMode('view'),
      };
    },
  };
});
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  locationQuery: (id: string) => ({
    queryKey: ['locations', 'detail', id],
    queryFn: async () => {
      await readHeld;
      return record;
    },
  }),
  picklistQuery: (type: string) => ({ queryKey: ['picklists', type], queryFn: () => Promise.resolve([]) }),
  displayNamesQuery: (ids: string[]) => ({
    queryKey: ['users', 'display-names', ids],
    queryFn: () => Promise.resolve({}),
  }),
  picklistLabelsQuery: (ids: string[]) => ({ queryKey: ['labels', ids], queryFn: () => Promise.resolve({}) }),
  premiseNotesQuery: (id: string) => ({
    queryKey: ['locations', 'notes', id],
    queryFn: () => Promise.resolve({ locationId: id, recordNumber: 5000, notes: [], shared: [] }),
  }),
  locationAreasQuery: (id: string) => ({ queryKey: ['locations', 'areas', id], queryFn: () => Promise.resolve([]) }),
  premiseTypesQuery: { queryKey: ['nibrs-code-lists'], queryFn: () => Promise.reject(new Error('refused')) },
  locationMatchesQuery: (request: unknown) => ({
    queryKey: ['locations', 'matches', request],
    queryFn: () => findMatches(request) as unknown,
    enabled: request !== undefined,
  }),
  saveLocation: (...args: unknown[]) => saveLocation(...args) as unknown,
  deleteLocation: (...args: unknown[]) => deleteLocation(...args) as unknown,
  verifyLocation: (...args: unknown[]) => verifyLocation(...args) as unknown,
}));

const { LocationScreen } = await import('./LocationScreen');

const base = {
  id: '11111111-1111-4111-8111-111111111111',
  recordNumber: 5000,
  jurisdictionId: 'j',
  agencyId: 'a',
  kind: 'Address',
  streetNumber: '100',
  streetAddress: 'Main',
  city: 'Austin',
  commonPlaceName: 'City Hall',
  isLocked: false,
  lockedByUserId: null,
  createdBy: 'u',
  modifiedBy: null,
  createdAtUtc: '2026-01-01T12:00:00',
  updatedAtUtc: '2026-01-02T12:00:00',
  version: 'aaaaaaaa-0000-4000-8000-000000000001',
} as unknown as Location;
const detail = ['locations', 'detail', base.id];

function show(location: Location) {
  record = location;
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <LocationScreen id={location.id} />
    </QueryClientProvider>,
  );
  return client;
}

beforeEach(() => {
  steps.length = 0;
  readHeld = undefined;
  saveLocation.mockReset();
  findMatches.mockReset();
  findMatches.mockResolvedValue([]);
  deleteLocation.mockReset();
  navigate.mockClear();
});

describe('LocationScreen', () => {
  it('offers the related records, and no classic view: the classic location page is gone (classic retirement A4)', async () => {
    show(base);
    expect(await screen.findByRole('link', { name: 'Related records' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /classic view/ })).not.toBeInTheDocument();
  });

  it('shows the files outside Modify too, unchangeable while another user holds the lock, and not without records.read (1.8 PR 6b)', async () => {
    show(base);
    const files = await screen.findByRole('region', { name: 'Attachments' });
    expect(files).toHaveTextContent(`Files of locations ${base.id}, changeable`);
    cleanup();
    show({ ...base, isLocked: true, lockedByUserId: 'someone-else' } as Location);
    expect(await screen.findByText(/^Files of locations .*, read only$/)).toBeInTheDocument();
    cleanup();
    const saved = user.permissions;
    user.permissions = saved.filter((p) => p !== 'records.read');
    try {
      show(base);
      await screen.findByRole('heading', { level: 1 });
      expect(screen.queryByRole('region', { name: 'Attachments' })).toBeNull();
    } finally {
      user.permissions = saved;
    }
  });

  it('shows only what is recorded while reading, and only the fields of the kind while editing (1.12 PR 8)', async () => {
    show({
      ...base,
      kind: 'Intersection',
      streetNumber: null,
      streetAddress: '15th',
      crossStreetName: 'K',
      commonPlaceName: null,
      streetLine: '15th St & K Ave',
    } as Location);
    expect(await screen.findByRole('textbox', { name: 'Cross street name' })).toHaveValue('K');
    expect(screen.getByText('Intersection')).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'ZIP' })).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Coordinates' })).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Not entered yet' })).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: /Modify/ }));
    expect(screen.getByRole('radio', { name: 'Intersection' })).toBeChecked();
    expect(screen.queryByRole('textbox', { name: /Street #/ })).not.toBeInTheDocument();
    // What is empty is one line, and opens with the focus in its first field.
    await userEvent.click(screen.getByRole('button', { name: 'Add coordinates' }));
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Latitude' })).toHaveFocus());
    await userEvent.paste('33.0198, -96.6989');
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Longitude' })).toHaveValue('-96.6989'));
    expect(screen.getByRole('textbox', { name: 'Latitude' })).toHaveValue('33.0198');
    expect(screen.getByText('Typed in.')).toBeInTheDocument();
  });

  it('says what a change of kind will not keep', async () => {
    show(base);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await userEvent.click(screen.getByRole('radio', { name: 'Intersection' }));
    expect(screen.getByText('Not kept with this kind of location: Street #.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('radio', { name: 'Street address' }));
    expect(screen.queryByText(/Not kept with this kind/)).not.toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /Street #/ })).toHaveValue('100');
  });

  it('turns two streets typed in one box into an intersection when asked', async () => {
    show({ ...base, streetNumber: null, streetAddress: 'Fifteenth & K' } as Location);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await userEvent.click(screen.getByRole('button', { name: 'Record both streets' }));
    expect(screen.getByRole('radio', { name: 'Intersection' })).toBeChecked();
    await waitFor(() => expect(screen.getByRole('textbox', { name: /Cross street/ })).toHaveFocus());
    expect(screen.getByRole('textbox', { name: /Cross street/ })).toHaveValue('K');
    expect(screen.getByRole('textbox', { name: /Street name/ })).toHaveValue('Fifteenth');
  });

  it('keeps coordinate text nobody can read until it is taken away, which is not offered for a withheld one', async () => {
    const unread = {
      ...base,
      coordinates: 'behind the store',
      latitude: null,
      coordinatesUnreadable: true,
    } as Location;
    show(unread);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    expect(screen.getByText('behind the store')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('checkbox', { name: /Take this text away/ }));
    saveLocation.mockResolvedValue({ ...unread, coordinates: null });
    await userEvent.click(screen.getByRole('button', { name: /Save/ }));
    await waitFor(() => expect(saveLocation).toHaveBeenCalledTimes(1));
    expect((saveLocation.mock.calls[0] as [string, unknown])[1]).toMatchObject({
      dismissUnreadCoordinates: true,
      latitude: null,
    });
    cleanup();

    show({ ...unread, coordinates: '[Withheld] driveway' } as Location);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    expect(screen.getByText('[Withheld] driveway')).toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: /Take this text away/ })).not.toBeInTheDocument();
  });

  it('saves a named place that came without a name, and does not point at it', async () => {
    const nameless = { ...base, kind: 'NamedPlace', commonPlaceName: null, placeNames: [] } as unknown as Location;
    show(nameless);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    expect(screen.getByRole('textbox', { name: 'Place name' })).toHaveValue('');
    await userEvent.type(screen.getByRole('textbox', { name: /City/ }), ' Hills');
    saveLocation.mockResolvedValue(nameless);
    await userEvent.click(screen.getByRole('button', { name: /Save/ }));
    await waitFor(() => expect(saveLocation).toHaveBeenCalledTimes(1));
    expect(document.body).not.toHaveTextContent(/withheld|hidden|protected/i);
  });

  it('looks in the index only when the address changes, and saves a match only once it is confirmed', async () => {
    const match = {
      locationId: '22222222-2222-4222-8222-222222222222',
      recordNumber: 5001,
      kind: 'Address',
      streetLine: '100 Elm',
      unit: null,
      city: 'Austin',
      zip: null,
      placeNames: ['The Annex'],
      isDeleted: false,
      score: 70,
      strength: 3,
      hasConflicts: true,
      evidence: [
        { code: 'street', strength: 3, points: 70, description: 'Same street and number' },
        { code: 'zip', strength: 0, points: -10, description: 'ZIP code differs' },
      ],
    };
    show(base);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await userEvent.click(screen.getByRole('textbox', { name: /City/ }));
    await userEvent.tab();
    expect(findMatches).not.toHaveBeenCalled();
    findMatches.mockResolvedValue([match]);
    const street = screen.getByRole('textbox', { name: /Street name/ });
    await userEvent.clear(street);
    await userEvent.type(street, 'Elm');
    expect(findMatches).not.toHaveBeenCalled();
    await userEvent.tab();
    const panel = await screen.findByRole('region', { name: 'May already be in the index' });
    expect(findMatches).toHaveBeenCalledWith(
      expect.objectContaining({ streetAddress: 'Elm', excludeLocationId: base.id }),
    );
    expect(panel).toHaveTextContent('The Annex · #5001 · Strong match');
    expect(panel).toHaveTextContent('Against: ZIP code differs');

    const { ApiProblem } = await import('../../api/problems');
    saveLocation.mockRejectedValueOnce(
      new ApiProblem(409, { code: 'location.possible-duplicate', matches: [match] } as never),
    );
    await userEvent.click(screen.getByRole('button', { name: /^Save/ }));
    const heading = await screen.findByRole('heading', { name: 'Is it one of these?' });
    await waitFor(() => expect(heading).toHaveFocus());
    await userEvent.click(screen.getByRole('button', { name: 'Save anyway' }));
    expect(screen.getByText('Tick the box to confirm that you have checked.')).toBeInTheDocument();
    expect(saveLocation).toHaveBeenCalledTimes(1);
    // The review is of this address: another kind of place ends it.
    await userEvent.click(screen.getByRole('radio', { name: 'Coordinates only' }));
    expect(screen.queryByRole('heading', { name: 'Is it one of these?' })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('radio', { name: 'Street address' }));
    expect(screen.queryByRole('heading', { name: 'Is it one of these?' })).not.toBeInTheDocument();
    saveLocation.mockRejectedValueOnce(
      new ApiProblem(409, { code: 'location.possible-duplicate', matches: [match] } as never),
    );
    await userEvent.click(screen.getByRole('button', { name: /^Save/ }));
    await screen.findByRole('heading', { name: 'Is it one of these?' });
    await userEvent.click(screen.getByRole('checkbox', { name: /I have checked/ }));
    saveLocation.mockResolvedValue({ ...base, streetAddress: 'Elm' });
    const askedBefore = findMatches.mock.calls.length;
    await userEvent.click(screen.getByRole('button', { name: 'Save anyway' }));
    await waitFor(() => expect(saveLocation).toHaveBeenCalledTimes(3));
    expect((saveLocation.mock.calls[2] as [string, unknown])[1]).toMatchObject({
      checkMatches: true,
      confirmedDifferentFrom: [match.locationId],
    });
    // Once as each kind of place was left; the save asks nothing more.
    await waitFor(() => expect(steps).toContain('release'));
    expect(findMatches).toHaveBeenCalledTimes(askedBefore);
  });

  it('forgets the matches of an edit that was discarded', async () => {
    const { ApiProblem } = await import('../../api/problems');
    show(base);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await userEvent.type(screen.getByRole('textbox', { name: /Street name/ }), ' Street');
    saveLocation.mockRejectedValueOnce(
      new ApiProblem(409, {
        code: 'location.possible-duplicate',
        matches: [{ locationId: 'm', recordNumber: 5001, placeNames: [], evidence: [], strength: 3 }],
      } as never),
    );
    await userEvent.click(screen.getByRole('button', { name: /^Save/ }));
    await screen.findByRole('heading', { name: 'Is it one of these?' });
    await userEvent.click(screen.getByRole('button', { name: /^Release/ }));
    await userEvent.click(await screen.findByRole('button', { name: 'Discard and release' }));
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    expect(screen.getByRole('textbox', { name: /Street name/ })).toHaveValue('Main');
    expect(screen.queryByRole('heading', { name: 'Is it one of these?' })).not.toBeInTheDocument();
  });

  it('splits a pair typed by hand only on leaving the box, and keeps an emptied description on screen', async () => {
    show(base);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await userEvent.click(screen.getByRole('button', { name: 'Add coordinates' }));
    const latitude = screen.getByRole('textbox', { name: 'Latitude' });
    await userEvent.type(latitude, '33.0198, -96.6989');
    expect(latitude).toHaveValue('33.0198, -96.6989');
    await userEvent.tab();
    await waitFor(() => expect(latitude).toHaveValue('33.0198'));
    expect(screen.getByRole('textbox', { name: 'Longitude' })).toHaveValue('-96.6989');

    await userEvent.click(screen.getByRole('radio', { name: 'Described place' }));
    await userEvent.type(screen.getByRole('textbox', { name: /Description/ }), 'Silo');
    await userEvent.click(screen.getByRole('radio', { name: 'Street address' }));
    await userEvent.clear(screen.getByRole('textbox', { name: /Description/ }));
    expect(screen.getByRole('textbox', { name: /Description/ })).toBeInTheDocument();
  });

  it('reads a comma typed for the decimal point as a mistake, not as both coordinates', async () => {
    show(base);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await userEvent.click(screen.getByRole('button', { name: 'Add coordinates' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Latitude' }), '33.0198');
    await userEvent.type(screen.getByRole('textbox', { name: 'Longitude' }), '-96,6989');
    await userEvent.click(screen.getByRole('button', { name: /^Save/ }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Longitude: Enter decimal degrees');
    expect(screen.getByRole('textbox', { name: 'Latitude' })).toHaveValue('33.0198');
    expect(saveLocation).not.toHaveBeenCalled();
  });

  it('keeps what was typed, the leave guard and the version the edit began from when a newer read lands', async () => {
    const client = show(base);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    const street = screen.getByRole('textbox', { name: /Street name/ });
    await userEvent.clear(street);
    await userEvent.type(street, 'Main Street');
    expect(blocker.shouldBlock()).toBe(true);

    // Someone else saved meanwhile (the user's own lock had lapsed): the re-read on focus brings a newer version.
    const newer = {
      ...base,
      commonPlaceName: 'Municipal Building',
      version: 'aaaaaaaa-0000-4000-8000-000000000002',
    } as Location;
    act(() => client.setQueryData(detail, newer));

    expect(street).toHaveValue('Main Street');
    // The field the user did not touch shows what the other user saved.
    await waitFor(() => expect(screen.getByRole('textbox', { name: /Place name/ })).toHaveValue('Municipal Building'));
    expect(blocker.shouldBlock()).toBe(true);

    saveLocation.mockResolvedValue({ ...newer, streetAddress: 'Main Street', version: 'v3' });
    await userEvent.click(screen.getByRole('button', { name: /Save/ }));
    await waitFor(() => expect(saveLocation).toHaveBeenCalledTimes(1));
    const [id, body] = saveLocation.mock.calls[0] as [string, Record<string, unknown>];
    expect(id).toBe(base.id);
    // The edit's base, so the server refuses this save over the newer version instead of overwriting it.
    expect(body.expectedVersion).toBe(base.version);
    expect(body.streetAddress).toBe('Main Street');
    // A field the user did not touch goes back as the newest read has it.
    expect(body.placeNames).toEqual(['Municipal Building']);
    // The server is asked to look for the changed address in the index.
    expect(body).toMatchObject({ kind: 'Address', checkMatches: true, confirmedDifferentFrom: [] });
  });

  it('follows a newer read while nothing is changed', async () => {
    const client = show(base);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    const newer = { ...base, streetAddress: 'Main Avenue', version: 'aaaaaaaa-0000-4000-8000-000000000002' };
    act(() => client.setQueryData(detail, newer));
    await waitFor(() => expect(screen.getByRole('textbox', { name: /Street name/ })).toHaveValue('Main Avenue'));
    expect(blocker.shouldBlock()).toBe(false);

    await userEvent.type(screen.getByRole('textbox', { name: /Place name/ }), ' annex');
    saveLocation.mockResolvedValue(newer);
    await userEvent.click(screen.getByRole('button', { name: /Save/ }));
    await waitFor(() => expect(saveLocation).toHaveBeenCalledTimes(1));
    expect((saveLocation.mock.calls[0] as [string, Record<string, unknown>])[1].expectedVersion).toBe(newer.version);
  });

  it('offers no second Save while the save waits for its re-read', async () => {
    show(base);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await userEvent.type(screen.getByRole('textbox', { name: /Street name/ }), ' Street');
    const updated = { ...base, streetAddress: 'Main Street', version: 'aaaaaaaa-0000-4000-8000-000000000002' };
    saveLocation.mockResolvedValue(updated);
    let letReadThrough = () => {};
    readHeld = new Promise((resolve) => (letReadThrough = resolve));
    record = updated;

    await userEvent.click(screen.getByRole('button', { name: /Save/ }));
    await waitFor(() => expect(saveLocation).toHaveBeenCalledTimes(1));
    // The save's answer is on screen (the form was reset from it), and the re-read of the list and record still waits.
    await waitFor(() => expect(screen.getByRole('textbox', { name: /Street name/ })).toHaveValue('Main Street'));
    expect(screen.getByRole('button', { name: /Saving/ })).toBeDisabled();
    expect(screen.getByRole('button', { name: /Delete location/ })).toBeDisabled();
    await userEvent.keyboard('{Alt>}s{/Alt}');
    expect(saveLocation).toHaveBeenCalledTimes(1);

    act(() => letReadThrough());
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(saveLocation).toHaveBeenCalledTimes(1);
  });

  it('another location opened while one is verified can be edited at once', async () => {
    let finishOther = () => {};
    verifyLocation
      .mockReturnValueOnce(new Promise<void>(() => {}))
      .mockReturnValueOnce(new Promise<void>((resolve) => (finishOther = resolve)));
    const events = userEvent.setup();
    record = base;
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const page = (id: string) => (
      <QueryClientProvider client={client}>
        <LocationScreen id={id} />
      </QueryClientProvider>
    );
    const { rerender } = render(page(base.id));
    await events.click(await screen.findByRole('button', { name: 'Verify' }));
    const other = { ...base, id: '22222222-2222-4222-8222-222222222222', recordNumber: 5001 };
    client.setQueryData(['locations', 'detail', other.id], other);
    record = other;
    rerender(page(other.id));
    expect(await screen.findByText('Location · #5001')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Modify/ })).toBeEnabled();

    // Verified too, and to its end, it does not open the first again, whose Verify has not ended.
    await events.click(screen.getByRole('button', { name: 'Verify' }));
    expect(screen.getByRole('button', { name: /Modify/ })).toBeDisabled();
    finishOther();
    await waitFor(() => expect(screen.getByRole('button', { name: /Modify/ })).toBeEnabled());
    record = base;
    rerender(page(base.id));
    expect(await screen.findByText(`Location · #${base.recordNumber}`)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Modify/ })).toBeDisabled();
  });

  it('starts no edit while Verify holds the lock, which it lets go at its end', async () => {
    let finish = () => {};
    verifyLocation.mockReturnValue(new Promise<void>((resolve) => (finish = resolve)));
    const events = userEvent.setup();
    show(base);
    await events.click(await screen.findByRole('button', { name: 'Verify' }));
    expect(screen.getByRole('button', { name: /Modify/ })).toBeDisabled();
    expect(screen.getByRole('button', { name: /Delete/ })).toBeDisabled();
    await events.keyboard('{Alt>}m{/Alt}');
    expect(steps).toEqual([]);
    finish();
    await waitFor(() => expect(screen.getByRole('button', { name: /Modify/ })).toBeEnabled());
    await events.keyboard('{Alt>}m{/Alt}');
    expect(steps).toEqual(['lock']);
    expect(screen.queryByRole('button', { name: /^Verify/ })).not.toBeInTheDocument();
  });

  // The order only: that the delete also waits for the lock's hold on other writes to end (an effect cleanup, which
  // act() flushes here before any await resumes) is the e2e test's, 'deleting a location returns to the list'.
  it('deletes while editing only once the lock is released, then leaves for the list', async () => {
    show(base);
    await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
    await userEvent.type(screen.getByRole('textbox', { name: /Street name/ }), ' Street');
    deleteLocation.mockImplementation(() => {
      steps.push('delete');
      return Promise.resolve();
    });
    await userEvent.click(screen.getByRole('button', { name: /Delete location/ }));
    await userEvent.click(await screen.findByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(navigate).toHaveBeenCalledWith({ to: '/locations', search: {} }));
    expect(steps).toEqual(['lock', 'release', 'delete']);
    expect(saveLocation).not.toHaveBeenCalled();
  });
});

it('drops the last kind’s errors when another kind is chosen', async () => {
  show(base);
  await userEvent.click(await screen.findByRole('button', { name: /Modify/ }));
  await userEvent.clear(screen.getByRole('textbox', { name: /Street name/ }));
  await userEvent.click(screen.getByRole('button', { name: /^Save/ }));
  expect(await screen.findByRole('alert')).toHaveTextContent('Street name: Enter the street name.');
  await userEvent.click(screen.getByRole('radio', { name: 'Coordinates only' }));
  await waitFor(() => expect(document.body).not.toHaveTextContent('Enter the street name.'));
  expect(screen.getByRole('alert')).toHaveTextContent('Latitude: Enter the latitude and longitude.');
});
