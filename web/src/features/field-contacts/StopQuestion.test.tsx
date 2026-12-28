// "From a motor vehicle stop?" is asked only where the agency's state asks for a stop's data, of whoever reads field contacts.
import { useForm } from 'react-hook-form';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import { vi } from 'vitest';
import type { FieldContactOptions } from './api';
import { contactOptions } from './testData';

let permissions: string[] = [];
let options: FieldContactOptions;
const asked = vi.fn();
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  fieldContactOptionsQuery: () => ({
    queryKey: ['options'],
    queryFn: () => {
      asked();
      return Promise.resolve(options);
    },
  }),
}));
const { StopQuestion } = await import('./StopQuestion');

function Asking({ isReadOnly = false }: { isReadOnly?: boolean }) {
  const { control } = useForm({ defaultValues: { fromMotorVehicleStop: '' } });
  return <StopQuestion formId="f" control={control} name="fromMotorVehicleStop" isReadOnly={isReadOnly} />;
}
const show = (isReadOnly = false) =>
  render(
    <QueryClientProvider client={new QueryClient()}>
      <Asking isReadOnly={isReadOnly} />
    </QueryClientProvider>,
  );

beforeEach(() => {
  permissions = ['fieldcontact.read'];
  options = contactOptions();
  asked.mockClear();
});

it('asks where the state does, with no answer chosen, and shows it unanswered to a reader', async () => {
  const form = show();
  expect(await screen.findByRole('radiogroup', { name: 'From a motor vehicle stop?' })).toBeInTheDocument();
  screen.getAllByRole('radio').forEach((r) => expect(r).not.toBeChecked());
  form.unmount();
  show(true);
  expect(await screen.findByRole('textbox', { name: 'From a motor vehicle stop?' })).toHaveValue('Not answered');
});

it('asks nothing in a state that does not, nor of someone who works with no field contacts', async () => {
  options = contactOptions(null);
  const elsewhere = show();
  await waitFor(() => expect(asked).toHaveBeenCalled());
  await new Promise((r) => setTimeout(r, 20));
  expect(elsewhere.container).toBeEmptyDOMElement();
  elsewhere.unmount();

  options = contactOptions();
  permissions = ['citation.read'];
  asked.mockClear();
  expect(show().container).toBeEmptyDOMElement();
  expect(asked).not.toHaveBeenCalled();
});
