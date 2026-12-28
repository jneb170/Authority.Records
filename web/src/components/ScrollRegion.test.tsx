import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { ScrollRegion } from './ScrollRegion';

describe('ScrollRegion', () => {
  it('is a labelled, focusable region marked for the layout checks', async () => {
    const { container } = render(
      <ScrollRegion label="Offenses by month">
        <table>
          <caption>Offenses by month</caption>
          <thead>
            <tr>
              <th scope="col">Offense</th>
              <th scope="col">January</th>
            </tr>
          </thead>
          <tbody>
            <tr>
              <td>Burglary</td>
              <td>4</td>
            </tr>
          </tbody>
        </table>
      </ScrollRegion>,
    );
    const region = screen.getByRole('region', { name: 'Offenses by month' });
    expect(region).toHaveAttribute('tabindex', '0');
    expect(region).toHaveAttribute('data-layout-scroll');
    await userEvent.tab();
    expect(region).toHaveFocus();
    expect((await axe(container)).violations).toEqual([]);
  });
});
