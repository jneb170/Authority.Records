import { render, screen } from '@testing-library/react';
import { axe } from 'vitest-axe';
import { LockBadge } from './LockBadge';
import { StatusBadge } from './StatusBadge';
import { SelectField, TextField } from './fields';

describe('TextField', () => {
  it('binds its label, spells out "required" and announces its error', async () => {
    const { container } = render(<TextField label="CFS number" isRequired error="Must be 30 characters or fewer." />);
    const input = screen.getByRole('textbox', { name: /CFS number/ });
    expect(input).toHaveAccessibleName(/^CFS number\s*\(required\)$/);
    expect(input).toHaveAttribute('aria-invalid', 'true');
    expect(input).toHaveAccessibleDescription('Must be 30 characters or fewer.');
    expect((await axe(container)).violations).toEqual([]);
  });
});

describe('SelectField', () => {
  it('has a labelled trigger', async () => {
    const { container } = render(
      <SelectField label="Status" options={[{ id: 'all', label: 'All statuses' }]} defaultSelectedKey="all" />,
    );
    expect(screen.getByRole('button', { name: /All statuses/ })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });
});

describe('badges', () => {
  it('carry their meaning in text, not colour alone', () => {
    render(
      <>
        <StatusBadge status="Voided" />
        <LockBadge holder="D. Reyes" />
        <LockBadge holder="you" isYou />
      </>,
    );
    expect(screen.getByText('Voided')).toBeInTheDocument();
    expect(screen.getByText('Locked · D. Reyes')).toBeInTheDocument();
    expect(screen.getByText('Locked by you')).toBeInTheDocument();
  });
});
