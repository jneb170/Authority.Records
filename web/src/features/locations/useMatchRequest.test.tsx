import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { locationValues } from './locationForm';
import { useMatchRequest } from './useMatchRequest';

const blank = locationValues();
const typed = { ...blank, streetNumber: '909', streetAddress: 'Maple', city: 'Plano' };
const getValues = () => typed;

function Form() {
  const { request, fields } = useMatchRequest(getValues, blank);
  return (
    <>
      <div ref={fields}>
        <input aria-label="City" />
      </div>
      <p>{request ? 'asked' : 'not asked'}</p>
      <button type="button">Save</button>
    </>
  );
}

describe('useMatchRequest', () => {
  it('asks when the keyboard leaves a field', () => {
    render(<Form />);
    fireEvent.focusOut(screen.getByLabelText('City'));
    expect(screen.getByText('asked')).toBeInTheDocument();
  });

  it('waits for a press to be over, so the answer does not move the button from under the pointer', async () => {
    render(<Form />);
    fireEvent.pointerDown(screen.getByRole('button'));
    fireEvent.focusOut(screen.getByLabelText('City'));
    expect(screen.getByText('not asked')).toBeInTheDocument();
    fireEvent.pointerUp(screen.getByRole('button'));
    expect(await screen.findByText('asked')).toBeInTheDocument();
  });
});
