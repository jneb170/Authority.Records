import { useState } from 'react';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { axe } from 'vitest-axe';
import { HeightField } from './HeightField';

function Harness({ initial = '', error, isReadOnly }: { initial?: string; error?: string; isReadOnly?: boolean }) {
  const [value, setValue] = useState(initial);
  return (
    <>
      <HeightField value={value} onChange={setValue} error={error} isReadOnly={isReadOnly} />
      <output data-testid="value">{value}</output>
    </>
  );
}

const box = () => screen.getByRole('textbox', { name: 'Height' });
const value = () => screen.getByTestId('value').textContent;

describe('HeightField', () => {
  it('is one box labelled Height that says how to type it, asks for digits, and passes axe', async () => {
    const { container } = render(<Harness initial={'5\'10"'} />);
    expect(box()).toHaveValue('5\'10"');
    expect(box()).toHaveAccessibleDescription(/510, 5-10, 5'10" or 70 \(inches\)/);
    expect(box()).toHaveAttribute('inputmode', 'numeric');
    expect(box()).toHaveAttribute('placeholder', '510');
    expect((await axe(container)).violations).toEqual([]);
  });

  it.each([
    ['510', '5\'10"'],
    ['70', '5\'10"'],
    ['5-10', '5\'10"'],
    ['6', '6\'0"'],
  ])('keeps %s as typed, and shows it back as %s on leaving', async (typed, shown) => {
    render(<Harness />);
    await userEvent.type(box(), typed);
    expect(value()).toBe(typed);
    await userEvent.tab();
    expect(box()).toHaveValue(shown);
    expect(value()).toBe(shown);
    expect(box()).not.toHaveAttribute('aria-invalid');
  });

  it('says on leaving what it could not read, and stops saying it on the next key', async () => {
    render(<Harness />);
    await userEvent.type(box(), '5.10');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    await userEvent.tab();
    expect(box()).toHaveValue('5.10');
    expect(screen.getByRole('alert')).toHaveTextContent('Type a height such as 510');
    expect(box()).toHaveAttribute('aria-invalid', 'true');
    expect(box()).toHaveAccessibleDescription(/Type a height such as 510/);
    await userEvent.type(box(), '{Backspace}');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('says on leaving that a height is out of range', async () => {
    render(<Harness />);
    await userEvent.type(box(), '11-0');
    await userEvent.tab();
    expect(screen.getByRole('alert')).toHaveTextContent('Height must be from 1 inch to 10 feet.');
  });

  it('shows a form error, tied to the box', () => {
    render(<Harness initial="70" error="Height is wrong." />);
    expect(box()).toHaveAttribute('aria-invalid', 'true');
    expect(box()).toHaveAccessibleDescription(/Height is wrong\./);
  });

  it('leaves a read-only value as it is', async () => {
    render(<Harness initial="70" isReadOnly />);
    await userEvent.click(box());
    await userEvent.tab();
    expect(box()).toHaveValue('70');
  });
});
