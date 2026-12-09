// The Property (Segment 3) panel (roadmap 1.10N PR 7): what the server's view says is reported, drawn as it is; withheld
// without property.read, never empty (D15); nothing reported, said so; each description with its value ("fixed by the
// FBI", D3) and report items; the derived None (D9); and past three seized drug entries, the two reported first and the
// choice of them, sent as chosen (D7). The view and the code lists are the tests' own (testLists.ts).
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { NibrsDrugEntry, NibrsDrugPriority, NibrsProperty } from './api';
import { PropertyPanel } from './PropertyPanel';
import { lists, noDrugPriority } from './testLists';

const drug = (
  drugType: string,
  label: string,
  quantity: number | null,
  measurement: string | null,
): NibrsDrugEntry => ({
  drugType,
  drugTypeLabel: `${drugType} = ${label}`,
  quantity,
  measurement,
  measurementLabel: measurement === 'KG' ? 'KG = Kilogram' : measurement === 'LB' ? 'LB = Pound' : null,
});

function show(property: NibrsProperty, { expected = true, canWrite = false, saves = true } = {}) {
  const setDrugPriority = vi.fn<(drugTypes: string[]) => Promise<boolean>>().mockResolvedValue(saves);
  const result = render(
    <section aria-label="Property">
      <PropertyPanel
        property={property}
        lists={lists}
        expected={expected}
        canWrite={canWrite}
        busy={false}
        setDrugPriority={setDrugPriority}
      />
    </section>,
  );
  return { ...result, setDrugPriority };
}

const fourDrugs: NibrsProperty = {
  withheld: false,
  segments: [
    {
      lossType: '6',
      lossTypeLabel: '6 = Seized',
      descriptions: [
        {
          code: '10',
          label: '10 = Drugs/Narcotics',
          value: null,
          dateRecovered: null,
          itemNumbers: [1],
          valueFixed: false,
        },
      ],
      stolenVehicles: null,
      recoveredVehicles: null,
      drugs: [
        drug('A', 'Crack Cocaine', 1.5, 'KG'),
        drug('E', 'Marijuana', 2.125, 'LB'),
        drug('X', 'Over 3 Drug Types', null, null),
      ],
      derived: false,
    },
  ],
  drugPriority: {
    ...noDrugPriority,
    seizedEntries: [
      drug('A', 'Crack Cocaine', 1.5, 'KG'),
      drug('E', 'Marijuana', 2.125, 'LB'),
      drug('F', 'Morphine', 2, 'FO'),
      drug('P', 'Other Depressants', 500, 'DU'),
    ],
    reportedFirst: [drug('A', 'Crack Cocaine', 1.5, 'KG'), drug('E', 'Marijuana', 2.125, 'LB')],
  },
};

describe('the property panel', () => {
  it('says the property is withheld without property.read, never that there is none', () => {
    show({ withheld: true, segments: null, drugPriority: null });
    expect(screen.getByText(/Withheld: you do not have permission to see the incident's property/)).toBeInTheDocument();
    expect(screen.queryByText(/No property is reported/)).not.toBeInTheDocument();
  });

  it('says the property is withheld even where no offense uses property, since segments may still be reported', () => {
    show({ withheld: true, segments: null, drugPriority: null }, { expected: false });
    expect(screen.getByText(/Withheld: you do not have permission to see the incident's property/)).toBeInTheDocument();
  });

  it('says when no property is reported on an incident whose offense uses it, and shows nothing otherwise', () => {
    const { unmount } = show({ withheld: false, segments: [], drugPriority: noDrugPriority });
    expect(screen.getByText(/No property is reported/)).toBeInTheDocument();
    unmount();

    const { container } = show({ withheld: false, segments: [], drugPriority: noDrugPriority }, { expected: false });
    expect(container.querySelector('section')).toBeEmptyDOMElement();
  });

  it('lists each segment with its descriptions, values, fixed values, recovery dates and report items, and passes axe', async () => {
    const { container } = show({
      withheld: false,
      segments: [
        {
          lossType: '5',
          lossTypeLabel: '5 = Recovered',
          descriptions: [
            {
              code: '20',
              label: '20 = Money',
              value: 40,
              dateRecovered: '2026-06-16',
              itemNumbers: [3],
              valueFixed: false,
            },
          ],
          stolenVehicles: null,
          recoveredVehicles: null,
          drugs: [],
          derived: false,
        },
        {
          lossType: '7',
          lossTypeLabel: '7 = Stolen/Etc.',
          descriptions: [
            {
              code: '07',
              label: '07 = Computer Hardware/Software',
              value: 1500,
              dateRecovered: null,
              itemNumbers: [1, 2],
              valueFixed: false,
            },
            {
              code: '09',
              label: '09 = Credit/Debit Cards',
              value: 0,
              dateRecovered: null,
              itemNumbers: [4],
              valueFixed: true,
            },
          ],
          stolenVehicles: 1,
          recoveredVehicles: null,
          drugs: [],
          derived: false,
        },
      ],
      drugPriority: noDrugPriority,
    });
    expect(screen.getByRole('heading', { name: '5 = Recovered' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: '7 = Stolen/Etc.' })).toBeInTheDocument();
    const computers = screen.getByText('07 = Computer Hardware/Software').closest('li');
    expect(computers).toHaveTextContent('07 = Computer Hardware/Software: $1,500 · items 1 and 2');
    expect(screen.getByText('09 = Credit/Debit Cards').closest('li')).toHaveTextContent(
      '09 = Credit/Debit Cards: $0 (fixed by the FBI) · item 4',
    );
    expect(screen.getByText('20 = Money').closest('li')).toHaveTextContent(/\$40, recovered .*2026.* · item 3/);
    expect(screen.getByText('Stolen vehicles (DE 18)').nextSibling).toHaveTextContent('1');
    expect(screen.queryByText(/Derived/)).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows the derived None as derived', () => {
    show({
      withheld: false,
      segments: [
        {
          lossType: '1',
          lossTypeLabel: '1 = None',
          descriptions: [],
          stolenVehicles: null,
          recoveredVehicles: null,
          drugs: [],
          derived: true,
        },
      ],
      drugPriority: noDrugPriority,
    });
    expect(screen.getByRole('heading', { name: '1 = None' })).toBeInTheDocument();
    expect(screen.getByText('Derived')).toBeInTheDocument();
    expect(
      screen.getByText(/Reported without being asked: every offense that uses property was attempted/),
    ).toBeInTheDocument();
  });

  it('says which two of more than three drugs are reported first, and why, read-only while not editing', () => {
    show(fourDrugs);
    expect(screen.getByText(/4 drug entries were seized, more than the three a report holds/)).toHaveTextContent(
      "Reported first: A = Crack Cocaine, 1.5 Kilogram and E = Marijuana, 2.125 Pound, with X = Over 3 Drug Types, by the agency's drug order.",
    );
    expect(screen.getByText(/^In order:/)).toHaveTextContent('F = Morphine, 2');
    expect(screen.queryByRole('button', { name: /Report first/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save the choice' })).not.toBeInTheDocument();
  });

  it('sends the drug types chosen to report first, in order, and offers a later one only after an earlier one', async () => {
    const { container, setDrugPriority } = show(fourDrugs, { canWrite: true });
    expect(screen.getByRole('button', { name: /Then/ })).toBeDisabled();
    await userEvent.click(screen.getByRole('button', { name: /Report first/ }));
    expect(screen.getAllByRole('option').map((o) => o.textContent)).toEqual([
      "The agency's order",
      'A = Crack Cocaine',
      'E = Marijuana',
      'F = Morphine',
      'P = Other Depressants',
    ]);
    await userEvent.click(screen.getByRole('option', { name: 'P = Other Depressants' }));
    await userEvent.click(screen.getByRole('button', { name: /Then/ }));
    expect(screen.queryByRole('option', { name: 'P = Other Depressants' })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('option', { name: 'F = Morphine' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save the choice' }));
    expect(setDrugPriority).toHaveBeenCalledWith(['P', 'F']);
    expect((await axe(container)).violations).toEqual([]);
  });

  it("returns to the agency's order, and shows the stored choice again after a refusal", async () => {
    const chosen: NibrsProperty = {
      ...fourDrugs,
      drugPriority: { ...(fourDrugs.drugPriority as NibrsDrugPriority), incidentChoice: ['E'] },
    };
    const { setDrugPriority } = show(chosen, { canWrite: true, saves: false });
    expect(screen.getByText(/as chosen for this incident\./)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /Report first/ }));
    await userEvent.click(screen.getByRole('option', { name: 'A = Crack Cocaine' }));
    expect(screen.getByRole('button', { name: /Report first/ })).toHaveTextContent('A = Crack Cocaine');
    await userEvent.click(screen.getByRole('button', { name: 'Save the choice' }));
    expect(setDrugPriority).toHaveBeenLastCalledWith(['A']);
    expect(await screen.findByRole('button', { name: /Report first/ })).toHaveTextContent('E = Marijuana');

    await userEvent.click(screen.getByRole('button', { name: "Follow the agency's order" }));
    expect(setDrugPriority).toHaveBeenLastCalledWith([]);
  });

  it('keeps a stored choice visible, and clearable, when three drug entries or fewer remain', async () => {
    const { setDrugPriority } = show(
      { withheld: false, segments: [], drugPriority: { ...noDrugPriority, incidentChoice: ['E', 'A'] } },
      { canWrite: true },
    );
    expect(screen.getByText(/This incident's choice of the drug types reported first/)).toHaveTextContent(
      '(E = Marijuana, A = Crack Cocaine)',
    );
    await userEvent.click(screen.getByRole('button', { name: "Follow the agency's order" }));
    expect(setDrugPriority).toHaveBeenCalledWith([]);
  });
});
