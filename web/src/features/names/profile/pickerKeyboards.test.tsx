// What the pickers of a person or a business ask of a phone's on-screen keyboard (roadmap 1.23, D11).
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { NamePicker } from '../../vehicles/NamePicker';
import { BusinessPicker } from './BusinessPicker';

it.each<[string, ReactNode]>([
  [
    'a person',
    <NamePicker key="n" id="p" label="Owner" value={undefined} onChange={() => undefined} removeLabel="Remove" />,
  ],
  ['a business', <BusinessPicker key="b" id="p" label="Owner" onChoose={() => undefined} />],
])('asks for a capital on each word of %s', (_, picker) => {
  render(<QueryClientProvider client={new QueryClient()}>{picker}</QueryClientProvider>);
  expect(screen.getByRole('combobox', { name: 'Owner' })).toHaveAttribute('autocapitalize', 'words');
});
