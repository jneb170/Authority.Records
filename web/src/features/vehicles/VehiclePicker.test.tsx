// The incident card's vehicle picker: a record number opens the vehicle (an audited view), so it is looked up only when
// the user asks (Find or Enter), never for each pause in typing; a number with no vehicle is said on the field.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { ApiProblem } from '../../api/problems';

// A plain function, not a spy, for the lookup's answer: the calls are counted in `asked`.
const asked: number[] = [];
let answer: () => Promise<unknown> = () => Promise.resolve(undefined);
const vehicleByNumber = (n: number) => {
  asked.push(n);
  return answer();
};

vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  vehicleByNumber: (n: number) => vehicleByNumber(n),
  searchByPlate: () => Promise.resolve({ items: [], pageNumber: 1, pageSize: 10, totalCount: 0 }),
}));

const { VehiclePicker } = await import('./VehiclePicker');

function show(onChoose = vi.fn()) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <form onSubmit={(e) => e.preventDefault()}>
        <VehiclePicker id="picker" onChoose={onChoose} />
      </form>
    </QueryClientProvider>,
  );
  return onChoose;
}

async function byNumber(u: ReturnType<typeof userEvent.setup>) {
  await u.click(screen.getByRole('button', { name: /Find the vehicle by/ }));
  await u.click(screen.getByRole('option', { name: 'Record number' }));
}

describe('VehiclePicker', () => {
  beforeEach(() => {
    asked.length = 0;
  });

  it('asks the on-screen keyboard for capitals for a plate', () => {
    show();
    expect(screen.getByRole('combobox', { name: /Vehicle in the index/ })).toHaveAttribute(
      'autocapitalize',
      'characters',
    );
  });

  it('opens a record number only on Find, never while the number is typed', async () => {
    const u = userEvent.setup();
    answer = () =>
      Promise.resolve({
        id: 'v1',
        recordNumber: 4821,
        modelYear: 2003,
        makeLabel: 'Honda',
        model: 'Accord',
        plates: [],
        isIdentified: true,
      });
    const onChoose = show();
    await byNumber(u);
    await u.type(screen.getByRole('textbox', { name: /^Record number/ }), '4821');
    await new Promise((r) => setTimeout(r, 400));
    expect(asked).toEqual([]);
    await u.click(screen.getByRole('button', { name: 'Find' }));
    await waitFor(() => expect(asked).toEqual([4821]));
    expect(onChoose).toHaveBeenCalledWith(expect.objectContaining({ id: 'v1', recordNumber: 4821 }));
  });

  it('says on the field when no vehicle the user can open has the number', async () => {
    const u = userEvent.setup();
    answer = () =>
      Promise.reject(
        new ApiProblem(404, { type: 'about:blank', title: 'Not found', status: 404, code: 'not-found' } as never),
      );
    const onChoose = show();
    await byNumber(u);
    await u.type(screen.getByRole('textbox', { name: /^Record number/ }), '77');
    await u.click(screen.getByRole('button', { name: 'Find' }));
    expect(await screen.findByText('No vehicle No. 77 that you can open.')).toBeInTheDocument();
    expect(onChoose).not.toHaveBeenCalled();
  });

  it('sends one lookup for Enter pressed twice while the first is out', async () => {
    const u = userEvent.setup();
    let settle: (v: unknown) => void = () => {};
    answer = () => new Promise((r) => (settle = r));
    const onChoose = show();
    await byNumber(u);
    await u.type(screen.getByRole('textbox', { name: /^Record number/ }), '9{Enter}{Enter}');
    expect(asked).toEqual([9]);
    settle({
      id: 'v9',
      recordNumber: 9,
      modelYear: 2019,
      makeLabel: 'Ford',
      model: 'F-150',
      plates: [],
      isIdentified: true,
    });
    await waitFor(() => expect(onChoose).toHaveBeenCalledTimes(1));
  });
});
