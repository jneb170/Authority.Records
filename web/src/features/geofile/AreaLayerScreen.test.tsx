// The beat and district screens with the API itself replaced: what a reader sees, and what an administrator can do to a layer's boundaries.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import type { Area, AreaLayer, AreaVersion } from './api';
import { active, beats, districts, draft, square } from './testData';

const navigate = vi.fn<(to: unknown) => Promise<void>>(() => Promise.resolve());
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, search }: { children: ReactNode; search?: { version?: string } }) => (
    <a href={`/app/admin/areas?${search?.version ?? ''}`}>{children}</a>
  ),
  useNavigate: () => navigate,
  useRouterState: () => undefined,
  useMatch: () => undefined,
}));
let permissions: string[] = [];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' } }),
}));
const { AreaLayerScreen } = await import('./AreaLayerScreen');
const { AreaLayersScreen } = await import('./AreaLayersScreen');

let layers: AreaLayer[] = [];
let versions: AreaVersion[] = [];
let areas: Record<string, Area[]> = {};
let answers: Record<string, () => Response> = {};
const sent: { what: string; body: unknown }[] = [];
const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status < 400 ? 'application/json' : 'application/problem+json' },
  });

/** The upload's XMLHttpRequest (api/clientUpload.test.ts tests what it does): it answers what a test has set for `load`. */
class FakeUpload {
  status = 0;
  responseText = '';
  private what = '';
  private readonly heard: Record<string, () => void> = {};
  open(method: string, url: string) {
    this.what = `${method} ${new URL(url).pathname.replace('/api/v1/area-layers/', '')}`;
  }
  setRequestHeader() {}
  getResponseHeader = () => (this.status < 400 ? 'application/json' : 'application/problem+json');
  addEventListener(event: string, run: () => void) {
    this.heard[event] = run;
  }
  send(form: FormData) {
    sent.push({
      what: this.what,
      body: Object.fromEntries(
        [...form].map(([name, value]) => [name, typeof value === 'string' ? value : value.name]),
      ),
    });
    void (async () => {
      const answer = answers['load']?.() ?? json({}, 500);
      this.status = answer.status;
      this.responseText = await answer.text();
      this.heard['load']?.();
    })();
  }
}

beforeEach(() => {
  permissions = ['location.read', 'admin.geofile'];
  layers = [beats, districts];
  versions = [draft, active];
  areas = {
    v1: [square('11', 0, { name: 'Park Blvd west' }), square('12', 1)],
    v2: [square('11', 0), square('13', 1)],
  };
  answers = {};
  sent.length = 0;
  navigate.mockClear();
  vi.stubGlobal('XMLHttpRequest', FakeUpload);
  vi.stubGlobal('fetch', async (input: Request | string) => {
    const url = new URL(typeof input === 'string' ? input : input.url, 'http://x');
    const path = url.pathname.replace('/api/v1/', '');
    if (typeof input === 'string' || path.includes('antiforgery'))
      return json({ headerName: 'X-T', requestToken: 't' });
    if (input.method !== 'GET') {
      const text = await input.clone().text();
      const what = `${input.method} ${path.replace('area-layers/', '')}`;
      sent.push({ what, body: text ? (JSON.parse(text) as unknown) : undefined });
      return answers[what.split(/[/ ]/).at(-1) ?? '']?.() ?? json({}, 200);
    }
    if (path === 'area-layers') return json(layers);
    if (path.endsWith('/versions')) return json(versions);
    const version = /versions\/([^/]+)\/areas$/.exec(path)?.[1];
    if (version) return json(areas[version] ?? []);
    if (path === 'locations/map-settings') return json({ mapsApiKey: null, startLatitude: 33, startLongitude: -96 });
    return json({}, 404);
  });
});

const newClient = () => new QueryClient({ defaultOptions: { queries: { retry: false } } });
function show(screenOf: ReactNode, client = newClient()) {
  return render(<QueryClientProvider client={client}>{screenOf}</QueryClientProvider>);
}
const mount = (asked?: string) => show(<AreaLayerScreen layerId={beats.id} asked={asked} />);

it('the list says of each layer what it is, what it lies within and whether its boundaries are in force', async () => {
  const { container } = show(<AreaLayersScreen />);
  const row = await screen.findByRole('row', { name: /Patrol beats/ });
  for (const text of ['Beat', 'Patrol districts', 'In force, 1 draft', 'May be used'])
    expect(within(row).getByText(text)).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'New layer' })).toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);
});

it('a new layer opens on its own page, which knows it before the list is read again', async () => {
  const sectors = {
    ...beats,
    id: '33333333-3333-4333-8333-333333333333',
    kind: 'Sector',
    name: 'Sectors',
    versions: 0,
  };
  answers['area-layers'] = () => json(sectors, 201);
  const client = newClient();
  client.setQueryData(['reports', 'catalog'], {});
  show(<AreaLayersScreen />, client);
  await userEvent.click(await screen.findByRole('button', { name: 'New layer' }));
  const form = await screen.findByRole('dialog');
  await userEvent.click(within(form).getByRole('button', { name: /What the areas are/ }));
  await userEvent.click(await screen.findByRole('option', { name: 'Sector' }));
  await userEvent.type(within(form).getByRole('textbox', { name: /Name/ }), 'Sectors');
  // What the page it goes to would read of the cache at that moment.
  let known: unknown;
  navigate.mockImplementationOnce(() => {
    known = client.getQueryData(['area-layers']);
    return Promise.resolve();
  });
  await userEvent.click(within(form).getByRole('button', { name: 'Add layer' }));
  await vi.waitFor(() => expect(navigate).toHaveBeenCalled());
  expect(known).toContainEqual(sectors);
  // The reports offer the layers.
  expect(client.getQueryState(['reports', 'catalog'])?.isInvalidated).toBe(true);
});

it('without admin.geofile everything is read and nothing can be changed', async () => {
  permissions = ['location.read'];
  const { container } = mount();
  expect(await screen.findByRole('heading', { name: 'In force since Jan 1, 2026' })).toBeInTheDocument();
  expect(await screen.findByRole('button', { name: /11 \(Park Blvd west\)/ })).toBeInTheDocument();
  expect(screen.getByRole('img', { name: /Drawing of 2 areas/ })).toBeInTheDocument();
  for (const name of [/Load boundaries/, /Change layer/, /Put in force/, /Delete/, /Work out/])
    expect(screen.queryByRole('button', { name })).toBeNull();
  expect((await axe(container)).violations).toEqual([]);
});

it('an area chosen in the list is marked in the drawing, and unmarked by choosing it again', async () => {
  const { container } = mount();
  const beat = await screen.findByRole('button', { name: /^12/ });
  await userEvent.click(beat);
  expect(beat).toHaveAttribute('aria-pressed', 'true');
  expect(container.querySelectorAll('[class*="areaChosen"]')).toHaveLength(1);
  await userEvent.click(beat);
  expect(container.querySelectorAll('[class*="areaChosen"]')).toHaveLength(0);
});

it('a draft is shown over the boundaries in force, with the codes it adds and leaves out, and a warning when it is far away', async () => {
  versions = [{ ...draft, farFromAgency: true, refusedCount: 2 }, active];
  const { container } = mount('v2');
  expect(await screen.findByText(/new 13; no longer there 12/)).toBeInTheDocument();
  expect(screen.getByText('Broken lines: the boundaries in force today.')).toBeInTheDocument();
  expect(screen.getByText('These areas are far from your agency')).toBeInTheDocument();
  // Loaded in another visit: which ones is known only from the file.
  expect(screen.getByText('2 shapes of the file were left out')).toBeInTheDocument();
  expect(screen.getByText('Load the file again to see which.')).toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);
});

it('putting a draft in force asks first, then offers to work out the reports that have their area by earlier boundaries', async () => {
  answers['activate'] = () =>
    json({ ...draft, status: 'Active', effectiveOn: '2026-06-01', inForceToday: true, reportsToRederive: 3 });
  answers['rederive'] = () => json({ reports: 3 }, 202);
  versions = [{ ...draft, effectiveOn: '2026-06-01' }, active];
  mount('v2');
  await userEvent.click(await screen.findByRole('button', { name: 'Put in force' }));
  const question = await screen.findByRole('alertdialog');
  expect(question).toHaveTextContent('This cannot be undone');
  expect(question).not.toHaveTextContent('older reports');
  expect(sent).toEqual([]);
  await userEvent.click(within(question).getByRole('button', { name: 'Put in force' }));
  expect(await screen.findByText(/3 reports of those days have their area by earlier boundaries/)).toBeInTheDocument();
  expect(sent[0]).toEqual({ what: `POST ${beats.id}/versions/v2/activate`, body: { replacesVersionId: null } });

  await userEvent.click(screen.getByRole('button', { name: 'Work out their areas again' }));
  const form = await screen.findByRole('dialog');
  expect(within(form).getByLabelText(/First day of the reports/)).toHaveValue('2026-06-01');
  await userEvent.click(within(form).getByRole('button', { name: 'Work out again' }));
  expect(within(form).getByText('Say why the areas are worked out again.')).toBeInTheDocument();
  expect(sent).toHaveLength(1);
  await userEvent.type(within(form).getByLabelText(/Why/), 'Beat 12 was drawn wrong');
  await userEvent.click(within(form).getByRole('button', { name: 'Work out again' }));
  expect(await screen.findByText('The areas of 3 reports are being worked out again')).toBeInTheDocument();
  expect(sent[1]?.body).toMatchObject({ fromDate: '2026-06-01', reason: 'Beat 12 was drawn wrong' });
});

it('says that a layer’s first boundaries give the older reports their area too', async () => {
  versions = [draft];
  mount('v2');
  await userEvent.click(await screen.findByRole('button', { name: 'Put in force' }));
  expect(await screen.findByRole('alertdialog')).toHaveTextContent('older reports get their area from them too');
});

it('says that areas are worked out again where the person can see none of the reports', async () => {
  answers['rederive'] = () => json({ reports: 0 }, 202);
  mount();
  await userEvent.click(await screen.findByRole('button', { name: 'Work out reports again' }));
  const form = await screen.findByRole('dialog');
  await userEvent.type(within(form).getByLabelText(/First day of the reports/), '2026-01-01');
  await userEvent.type(within(form).getByLabelText(/Last day/), '2026-02-01');
  await userEvent.type(within(form).getByLabelText(/Why/), 'Beat 12 was drawn wrong');
  await userEvent.click(within(form).getByRole('button', { name: 'Work out again' }));
  expect(
    await screen.findByText('The areas of the reports of those days are being worked out again'),
  ).toBeInTheDocument();
  expect(screen.getByText(/You can see none of them, or there are none/)).toBeInTheDocument();
});

it('names the version whose place it takes, so that the server can refuse if another took it meanwhile', async () => {
  versions = [{ ...draft, effectiveOn: active.effectiveOn }, active];
  answers['activate'] = () => json({ status: 409, code: 'area.version-replaces', detail: 'Another took it.' }, 409);
  mount('v2');
  await userEvent.click(await screen.findByRole('button', { name: 'Put in force' }));
  const question = await screen.findByRole('alertdialog');
  expect(question).toHaveTextContent('They take the place of beats-2026.geojson');
  await userEvent.click(within(question).getByRole('button', { name: 'Put in force' }));
  expect(await screen.findByText(/Another took it/)).toBeInTheDocument();
  expect(sent[0]?.body).toEqual({ replacesVersionId: 'v1' });
});

it('a draft is deleted after a question, and the page goes back to what is in force', async () => {
  answers['v2'] = () => new Response(null, { status: 204 });
  mount('v2');
  await userEvent.click(await screen.findByRole('button', { name: 'Delete draft' }));
  await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Delete draft' }));
  expect(await screen.findByText('The draft was deleted')).toBeInTheDocument();
  expect(sent.map((s) => s.what)).toEqual([`DELETE ${beats.id}/versions/v2`]);
  expect(navigate).toHaveBeenLastCalledWith(expect.objectContaining({ search: {} }));
});

describe('loading a file', () => {
  const geojson = new File(
    [
      JSON.stringify({
        type: 'FeatureCollection',
        features: [
          { type: 'Feature', properties: { FID: 1, BEAT: '11', DISTRICT: '1' } },
          { type: 'Feature', properties: { FID: 2, BEAT: '12', DISTRICT: '1' } },
        ],
      }),
    ],
    'beats.geojson',
    { type: 'application/geo+json' },
  );
  const open = async (chosen: File) => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: 'Load boundaries' }));
    const form = await screen.findByRole('dialog');
    await userEvent.upload(form.querySelector('input[type="file"]') as HTMLInputElement, chosen);
    return form;
  };

  it('picks the code and district from the file’s own properties, asks for the first day, then shows the draft and what was left out', async () => {
    answers['load'] = () =>
      json(
        { version: { ...draft, refusedCount: 1 }, refused: [{ number: 7, message: 'The ring is not closed.' }] },
        201,
      );
    const form = await open(geojson);
    expect(await within(form).findByRole('button', { name: /BEAT \(11, 12\)/ })).toBeInTheDocument();
    expect(within(form).getByRole('button', { name: /DISTRICT \(1\)/ })).toBeInTheDocument();
    expect((await axe(form)).violations).toEqual([]);
    await userEvent.click(within(form).getByRole('button', { name: 'Load as a draft' }));
    expect(within(form).getByText('Give the first day the boundaries apply to.')).toBeInTheDocument();
    expect(sent).toEqual([]);
    await userEvent.type(within(form).getByLabelText(/First day they apply/), '2027-01-01');
    await userEvent.click(within(form).getByRole('button', { name: 'Load as a draft' }));
    expect(await screen.findByText('Loaded as a draft')).toBeInTheDocument();
    expect(sent[0]).toEqual({
      what: `POST ${beats.id}/versions`,
      body: {
        format: 'GeoJson',
        effectiveOn: '2027-01-01',
        codeProperty: 'BEAT',
        parentCodeProperty: 'DISTRICT',
        file: 'beats.geojson',
      },
    });
    expect(navigate).toHaveBeenLastCalledWith(expect.objectContaining({ search: { version: 'v2' } }));
  });

  it('a table of address ranges asks for no property; a file of which nothing can be loaded says why, line by line', async () => {
    answers['load'] = () =>
      json(
        {
          status: 422,
          code: 'area.import-refused',
          title: 'No area of the file could be loaded',
          problems: [
            { number: 2, message: 'Side must be Odd, Even or Both.' },
            { number: 3, message: 'AreaCode is missing.' },
          ],
        },
        422,
      );
    const form = await open(new File(['StreetName\nMain'], 'ranges.csv', { type: 'text/csv' }));
    expect(within(form).queryByText(/code$/)).toBeNull();
    await userEvent.type(within(form).getByLabelText(/First day they apply/), '2027-01-01');
    await userEvent.click(within(form).getByRole('button', { name: 'Load as a draft' }));
    const list = await within(form).findByRole('list', { name: 'What was left out' });
    expect(
      within(list)
        .getAllByRole('listitem')
        .map((li) => li.textContent),
    ).toEqual(['Line 2: Side must be Odd, Even or Both.', 'Line 3: AreaCode is missing.']);
    expect(navigate).not.toHaveBeenCalled();
  });
});

it('a change to the layer sends the version it was read at, and shows a name that is taken on its field', async () => {
  answers[beats.id] = () =>
    json({ status: 422, code: 'area-layer.name-taken', detail: 'Another layer has that name.' }, 422);
  mount();
  await userEvent.click(await screen.findByRole('button', { name: 'Change layer' }));
  const form = await screen.findByRole('dialog');
  const name = within(form).getByRole('textbox', { name: /Name/ });
  await userEvent.clear(name);
  await userEvent.type(name, 'Patrol districts');
  await userEvent.click(within(form).getByRole('button', { name: 'Save' }));
  expect(await within(form).findByText('Another layer has that name.')).toBeInTheDocument();
  expect(name).toBeInvalid();
  expect(sent[0]).toEqual({
    what: `PUT ${beats.id}`,
    body: {
      kind: 'Beat',
      name: 'Patrol districts',
      parentLayerId: districts.id,
      usableInPublicOutputs: true,
      version: 3,
    },
  });
});

it('a save after another administrator’s change is refused again, not sent with the newer version', async () => {
  answers[beats.id] = () => json({ status: 409, code: 'concurrency', detail: 'Somebody else changed it.' }, 409);
  mount();
  await userEvent.click(await screen.findByRole('button', { name: 'Change layer' }));
  const form = await screen.findByRole('dialog');
  // The other administrator's change, which the refusal has the page read.
  layers = [{ ...beats, name: 'Beats of 2027', version: 4 }, districts];
  const save = within(form).getByRole('button', { name: 'Save' });
  await userEvent.click(save);
  expect(await screen.findByRole('heading', { level: 1, name: 'Beats of 2027', hidden: true })).toBeInTheDocument();
  await userEvent.click(save);
  await vi.waitFor(() => expect(sent).toHaveLength(2));
  expect(sent.map((s) => (s.body as { version: number }).version)).toEqual([3, 3]);
});

it('a layer just changed is changed again from what was saved, before the list is read again', async () => {
  answers[beats.id] = () => json({ ...beats, name: 'Beats of 2027', version: 4 });
  const client = newClient();
  show(<AreaLayerScreen layerId={beats.id} asked={undefined} />, client);
  await userEvent.click(await screen.findByRole('button', { name: 'Change layer' }));
  vi.spyOn(client, 'invalidateQueries').mockResolvedValue();
  await userEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Save' }));
  expect(await screen.findByRole('heading', { level: 1, name: 'Beats of 2027' })).toBeInTheDocument();
  await userEvent.click(screen.getByRole('button', { name: 'Change layer' }));
  const again = await screen.findByRole('dialog');
  await userEvent.click(within(again).getByRole('button', { name: 'Save' }));
  await vi.waitFor(() => expect(sent).toHaveLength(2));
  expect(sent[1]?.body).toMatchObject({ name: 'Beats of 2027', version: 4 });
});

it('areas of the kind Other are called what the layer is, and those of two words by both', async () => {
  layers = [
    { ...beats, kind: 'CensusTract' },
    { ...districts, kind: 'Other', name: 'Library zones' },
  ];
  versions = [active];
  areas = { v1: [square('5', 0, { name: 'Census tract 5', parentCode: '3' })] };
  mount();
  // Not "5 (Census tract 5)", nor "Other 3".
  expect(await screen.findByRole('button', { name: /^5\s*Library zones 3$/ })).toBeInTheDocument();
});

it('a table of address ranges has a list and no drawing', async () => {
  versions = [{ ...active, format: 'AddressRanges', addressRangeCount: 5, box: null }];
  areas = { v1: [square('11', 0, { geometry: null, box: null, addressRanges: 5 })] };
  mount();
  const row = await screen.findByText('District 1 · 5 address ranges');
  expect(row).toBeInTheDocument();
  expect(screen.queryByRole('img', { name: /Drawing/ })).toBeNull();
});
