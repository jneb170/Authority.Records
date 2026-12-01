// The warrant form's fields for a closed warrant: only its notes and the paper's location stay editable, as
// Warrant.Update allows (D5); every other fact is read only. The level's hint is for entry only.
import { useEffect, type ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useForm } from 'react-hook-form';
import { vi } from 'vitest';

vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: ['warrant.write', 'name.read'] }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));

const { WarrantFields } = await import('./WarrantFields');
const { aWarrant, options } = await import('./testWarrant');
const { emptyCharge, warrantValues } = await import('./warrantForm');
type WarrantFormValues = import('./warrantForm').WarrantFormValues;

let lastValues: (() => WarrantFormValues) | undefined;
function Fields({
  closed,
  isCreate = false,
  values = warrantValues(aWarrant()),
}: {
  closed: boolean;
  isCreate?: boolean;
  values?: WarrantFormValues;
}) {
  const form = useForm({ defaultValues: values });
  useEffect(() => {
    lastValues = () => form.getValues();
  }, [form]);
  return (
    <WarrantFields form={form} formId="f" options={options} isReadOnly={false} closed={closed} isCreate={isCreate} />
  );
}

const mount = (children: ReactNode) =>
  render(<QueryClientProvider client={new QueryClient()}>{children}</QueryClientProvider>);

describe('the fields of a closed warrant', () => {
  it('leave only the notes and the paper’s location editable', () => {
    mount(<Fields closed />);
    expect(screen.getByText(/This warrant is closed: only its notes/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /^Warrant #/ })).toHaveAttribute('readonly');
    expect(screen.getByRole('textbox', { name: /^Offense as written/ })).toHaveAttribute('readonly');
    expect(screen.getByRole('textbox', { name: /^Where the paper is/ })).not.toHaveAttribute('readonly');
    expect(screen.getByRole('textbox', { name: /^Notes/ })).not.toHaveAttribute('readonly');
    expect(screen.queryByRole('button', { name: /Add a charge written out/ })).toBeNull();
  });

  it('leave every fact editable on an active warrant, the level following the charges only at entry', () => {
    const { unmount } = mount(<Fields closed={false} />);
    expect(screen.getByRole('textbox', { name: /^Warrant #/ })).not.toHaveAttribute('readonly');
    expect(screen.queryByText('Follows the charges from the catalog until you choose.')).toBeNull();
    unmount();
    mount(<Fields closed={false} isCreate />);
    expect(screen.getByText('Follows the charges from the catalog until you choose.')).toBeInTheDocument();
  });

  it('at entry, drops the level the catalog charges set once no catalog charge is left (D10)', async () => {
    const catalog = { ...emptyCharge(), chargeId: 'c1', chargeLabel: 'Burglary', chargeLevel: 'Felony' };
    const written = { ...emptyCharge(), offenseText: 'Criminal mischief' };
    const values = { ...warrantValues(aWarrant()), level: 'Felony', charges: [catalog, written] };
    mount(<Fields closed={false} isCreate values={values} />);
    await userEvent.setup().click(screen.getByRole('button', { name: 'Remove charge 1' }));
    expect(lastValues?.().level).toBe('');
  });
});
