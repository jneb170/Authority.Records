import { describe, expect, it } from 'vitest';
import type { Name } from '../api';
import { proposalFormValues, proposalRows } from './proposalValues';
import type { NameProposedUpdate } from './proposalsApi';

const name = {
  id: 'n',
  nameType: 'Person',
  lastOrBusinessName: 'Carter',
  firstName: 'Marcus',
  middleName: null,
  heightInches: 71,
  weightLbs: null,
  sexId: 'sex-m',
  socialSecurityNumber: '***-**-6789',
  primaryPhone: '972-555-0100',
  primaryPhoneExtension: null,
  isCitizen: false,
  dateOfBirth: '1994-03-12T00:00:00',
} as unknown as Name;

const proposal = (values: NameProposedUpdate['values']): NameProposedUpdate => ({
  id: 'p1',
  source: 'AutoLink',
  proposedAtUtc: '2026-12-01T12:00:00Z',
  proposedByUserId: 'u1',
  proposedByAgencyId: 'a',
  fields: [],
  values,
});

const label = (_type: string, id: string | null | undefined) => (id ? `label of ${id}` : undefined);

describe('proposalRows', () => {
  it('lists only what the proposal holds, beside what the record holds now', () => {
    const rows = proposalRows(
      {
        middleName: 'James',
        sexId: 'sex-f',
        heightInches: 64,
        weightLbs: 150,
        socialSecurityNumber: '***-**-4321',
        primaryPhone: '214-555-0199',
        primaryPhoneExtension: '12',
        isCitizen: true,
        dateOfBirth: '1994-03-13T00:00:00',
      },
      name,
      label,
    );
    expect(rows).toEqual([
      { label: 'Middle name', current: undefined, proposed: 'James' },
      { label: 'Sex', current: 'label of sex-m', proposed: 'label of sex-f' },
      { label: 'Date of birth', current: '03/12/1994', proposed: '03/13/1994' },
      { label: 'Height', current: '5′ 11″', proposed: '5′ 4″' },
      { label: 'Weight', current: undefined, proposed: '150 lb' },
      // Both masked, as the API answers them.
      { label: 'SSN', current: '***-**-6789', proposed: '***-**-4321' },
      { label: 'Primary phone', current: '972-555-0100', proposed: '214-555-0199 ext. 12' },
      { label: 'US citizen', current: 'No', proposed: 'Yes' },
    ]);
  });
});

describe('proposalFormValues', () => {
  it('fills only the proposed fields, the SSN as the proposal’s masked value and id', () => {
    expect(
      proposalFormValues(
        proposal({
          firstName: 'Mark',
          heightInches: 64,
          weightLbs: 150,
          dateOfBirth: '1994-03-13T00:00:00',
          socialSecurityNumber: '***-**-4321',
          workPhoneExtension: '7',
          isCitizen: false,
        }),
      ),
    ).toEqual({
      firstName: 'Mark',
      heightFeet: '5',
      heightInches: '4',
      weightLbs: '150',
      dateOfBirth: '1994-03-13',
      ssnProposalId: 'p1',
      ssnProposalMasked: '***-**-4321',
      ssnReplace: true,
      ssn: '',
      // A phone is its number and extension together.
      workPhone: '',
      workPhoneExtension: '7',
      isCitizen: false,
    });
  });

  it('copies nothing the proposal leaves out', () => {
    expect(proposalFormValues(proposal({}))).toEqual({});
  });
});
