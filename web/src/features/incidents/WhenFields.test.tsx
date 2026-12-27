// Post-MVP item 2, "When it happened": the incident's three times as Start a report and the editor show them.
import { render, screen } from '@testing-library/react';
import { useForm, useWatch } from 'react-hook-form';
import { axe } from 'vitest-axe';
import type { IncidentFormValues } from './incidentForm';
import { WhenFields } from './WhenFields';

const zone = 'America/Chicago';
const blank: IncidentFormValues = {
  incidentNum: '',
  cfsNum: '',
  localNum: '',
  description: '',
  occurredOn: '',
  occurredOnChoice: undefined,
  occurredTo: '',
  occurredToChoice: undefined,
  reportedOn: '',
  reportedOnChoice: undefined,
  locationId: null,
};

function Harness({ values, isReadOnly = false }: { values: Partial<IncidentFormValues>; isReadOnly?: boolean }) {
  const form = useForm<IncidentFormValues>({ defaultValues: { ...blank, ...values } });
  const watched = useWatch({ control: form.control }) as IncidentFormValues;
  return (
    <form aria-label="Times">
      <WhenFields
        formId="t"
        control={form.control}
        values={watched}
        errors={form.formState.errors}
        setValue={form.setValue}
        zone={zone}
        ambiguousLocalTime="Ask"
        isReadOnly={isReadOnly}
      />
    </form>
  );
}

describe('when it happened', () => {
  it('shows occurred from, occurred to and reported on, in that order, each on the agency clock', async () => {
    const { container } = render(
      <Harness
        values={{ occurredOn: '2026-11-26T02:00', occurredTo: '2026-11-26T06:30', reportedOn: '2026-11-26T06:40' }}
      />,
    );
    const from = screen.getByRole('group', { name: 'Occurred from' });
    const to = screen.getByRole('group', { name: 'Occurred to' });
    const reported = screen.getByRole('group', { name: 'Reported on' });
    expect(from.compareDocumentPosition(to) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(to.compareDocumentPosition(reported) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(screen.getAllByRole('button', { name: 'Help' })).toHaveLength(3);
    expect(screen.getByLabelText('Occurred to, date')).toHaveValue('2026-11-26');
    expect(screen.getByRole('textbox', { name: 'Reported on, time' })).toHaveValue('06:40');
    // Each time names its zone beside it, by the date entered: no sentence about the time zone.
    expect(screen.getAllByText('CST')).toHaveLength(3);
    expect(screen.queryByText(new RegExp(zone))).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('asks which of a repeated hour is meant beside the time that falls in it, and only there', () => {
    render(<Harness values={{ occurredOn: '2026-11-01T00:30', occurredTo: '2026-11-01T01:30' }} />);
    expect(
      screen.getByRole('button', {
        name: /Occurred to: that time happens twice \(the clocks went back\)\. Which one\?/,
      }),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Occurred from: that time happens twice/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Reported on: that time happens twice/ })).not.toBeInTheDocument();
  });

  it('reads without help or choices when the report is not being edited', () => {
    render(<Harness isReadOnly values={{ occurredOn: '2026-11-01T01:30', occurredOnChoice: 'later' }} />);
    expect(screen.queryByRole('button', { name: /happens twice/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Help' })).not.toBeInTheDocument();
  });
});
