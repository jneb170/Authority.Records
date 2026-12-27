import { useState } from 'react';
import { act, fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import { DateTimeField } from './DateTimeField';

function Harness({
  initial = '',
  onValue,
  error,
  ...rest
}: {
  initial?: string;
  onValue?: (v: string) => void;
  error?: string;
  isReadOnly?: boolean;
  isDisabled?: boolean;
  showNow?: boolean;
  recordedIn?: { value: string; zone: string };
  timeZone?: string;
}) {
  const [value, setValue] = useState(initial);
  return (
    <>
      <DateTimeField
        label="Occurred on"
        description="Leave blank for now."
        timeZone="America/Chicago"
        value={value}
        onChange={(v) => {
          setValue(v);
          onValue?.(v);
        }}
        error={error}
        {...rest}
      />
      <output data-testid="value">{value}</output>
      <button type="button" onClick={() => setValue('2027-01-02T03:04')}>
        Load another
      </button>
    </>
  );
}

const date = () => screen.getByLabelText('Occurred on, date');
const time = () => screen.getByRole('textbox', { name: 'Occurred on, time' });
const value = () => screen.getByTestId('value').textContent;

afterEach(() => vi.useRealTimers());

describe('DateTimeField', () => {
  it('names its parts after the label, groups them, and passes axe', async () => {
    const { container } = render(<Harness initial="2026-11-26T14:30" />);
    expect(screen.getByRole('group', { name: 'Occurred on' })).toBeInTheDocument();
    expect(date()).toHaveValue('2026-11-26');
    expect(time()).toHaveValue('14:30');
    expect(time()).toHaveAccessibleDescription(/1430, 14:30 or 2:30p.*Leave blank for now\./);
    expect((await axe(container)).violations).toEqual([]);
  });

  it.each([
    ['1430', '14:30'],
    ['2:30p', '14:30'],
    ['930', '09:30'],
  ])('takes the time typed as %s and shows it as %s on leaving', async (typed, shown) => {
    render(<Harness initial="2026-11-26T08:00" />);
    await userEvent.clear(time());
    await userEvent.type(time(), typed);
    // The value is whole while the text is still as typed.
    expect(value()).toBe(`2026-11-26T${shown}`);
    expect(time()).toHaveValue(typed);
    await userEvent.tab();
    expect(time()).toHaveValue(shown);
  });

  it('keeps a half-entered value as typed and says what it understands on leaving', async () => {
    render(<Harness />);
    fireEvent.change(date(), { target: { value: '2026-11-26' } });
    expect(value()).toBe('2026-11-26T');
    await userEvent.type(time(), '2:3x');
    expect(value()).toBe('2026-11-26T2:3x');
    await userEvent.tab();
    expect(time()).toHaveAccessibleDescription(/Type a time such as 1430, 14:30 or 2:30p\./);
    expect(time()).toBeInvalid();
    expect(date()).toBeInvalid();
  });

  it('gives an empty value when both parts are cleared', async () => {
    render(<Harness initial="2026-11-26T14:30" />);
    await userEvent.clear(time());
    expect(value()).toBe('2026-11-26T');
    fireEvent.change(date(), { target: { value: '' } });
    expect(value()).toBe('');
  });

  it("fills the date and time with Now on the given zone's clock", async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(Date.UTC(2026, 11, 18, 3, 5)); // 21:05 the day before in Chicago
    render(<Harness />);
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Occurred on: now' }));
    });
    expect(value()).toBe('2026-12-17T21:05');
    expect(date()).toHaveValue('2026-12-17');
    expect(time()).toHaveValue('21:05');
  });

  it('takes a value set from outside in place of what was typed', async () => {
    render(<Harness initial="2026-11-26T08:00" />);
    await userEvent.clear(time());
    await userEvent.type(time(), '1430');
    await userEvent.click(screen.getByRole('button', { name: 'Load another' }));
    expect(date()).toHaveValue('2027-01-02');
    expect(time()).toHaveValue('03:04');
  });

  it("shows the form's error on both parts", () => {
    render(<Harness error="Enter a date and time." />);
    expect(date()).toHaveAccessibleDescription(/Enter a date and time\./);
    expect(time()).toHaveAccessibleDescription(/Enter a date and time\./);
  });

  it('keeps a date the browser holds half typed, which fires no change, as entered when the date is left', () => {
    render(<Harness />);
    Object.defineProperty(date(), 'validity', { value: { badInput: true }, configurable: true });
    fireEvent.blur(date());
    expect(value()).toBe('?T');
  });

  it('announces a time it does not understand as the time is left', async () => {
    render(<Harness initial="2026-11-26T08:00" />);
    await userEvent.clear(time());
    await userEvent.type(time(), '2400');
    await userEvent.tab();
    expect(screen.getByRole('alert')).toHaveTextContent('Type a time such as 1430, 14:30 or 2:30p.');
  });

  it("announces a time it does not understand even where the form's error stood", async () => {
    render(<Harness initial="2026-11-26T08:00" error="Enter a date and time." />);
    expect(screen.queryByRole('alert')).toBeNull();
    await userEvent.clear(time());
    await userEvent.type(time(), '99x');
    await userEvent.tab();
    expect(screen.getByRole('alert')).toHaveTextContent('Type a time such as 1430, 14:30 or 2:30p.');
  });

  it('disables both parts and offers no Now when disabled', () => {
    render(<Harness initial="2026-11-26T08:00" isDisabled />);
    expect(date()).toBeDisabled();
    expect(time()).toBeDisabled();
    expect(screen.queryByRole('button', { name: /now/ })).toBeNull();
  });

  it('names the zone beside the time by its short name, for the date entered', () => {
    const { rerender } = render(<Harness initial="2026-12-25T22:16" />);
    expect(screen.getByText('CST')).toBeVisible();
    expect(time()).toHaveAccessibleDescription(/^CST /);
    // No sentence about the time zone: the short name is all a screen says.
    expect(screen.queryByText(/America\/Chicago/)).toBeNull();
    rerender(<Harness key="summer" initial="2026-07-04T22:16" />);
    expect(screen.getByText('CDT')).toBeVisible();
    // Only the date is in: the zone of that day.
    rerender(<Harness key="date" initial="2026-07-04T" />);
    expect(screen.getByText('CDT')).toBeVisible();
    // The hour that came twice when the clocks went back: both, until the screen's question says which.
    rerender(<Harness key="twice" initial="2026-11-01T01:30" />);
    expect(screen.getByText('CDT/CST')).toBeVisible();
    // Read only, the zone still stands beside the time.
    rerender(<Harness key="read" initial="2026-12-25T22:16" isReadOnly />);
    expect(screen.getByText('CST')).toBeVisible();
  });

  it('names the zone a stored time was recorded in until the time is changed', async () => {
    render(<Harness initial="2026-12-25T09:00" recordedIn={{ value: '2026-12-25T09:00', zone: 'EST' }} />);
    expect(screen.getByText('EST')).toBeVisible();
    expect(time()).toHaveAccessibleDescription(/^EST /);
    await userEvent.clear(time());
    await userEvent.type(time(), '1000');
    expect(screen.getByText('CST')).toBeVisible();
    expect(screen.queryByText('EST')).toBeNull();
  });

  it('names no zone before the zone is known', () => {
    render(<Harness initial="2026-12-25T22:16" timeZone={undefined} />);
    expect(screen.queryByText('CST')).toBeNull();
    expect(time()).not.toHaveAccessibleDescription(/CST/);
  });

  it('offers no Now when read only, for a time never now, or before the zone is known', () => {
    const { rerender } = render(<Harness isReadOnly />);
    expect(screen.queryByRole('button', { name: /now/ })).toBeNull();
    rerender(<Harness showNow={false} />);
    expect(screen.queryByRole('button', { name: /now/ })).toBeNull();
    rerender(<Harness timeZone={undefined} />);
    expect(screen.queryByRole('button', { name: /now/ })).toBeNull();
  });
});
