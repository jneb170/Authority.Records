// Post-MVP item 1: the officers of record as the incident screen stages them and the save sends them.
import type { OfficerOfRecord } from './api';
import {
  addAssisting,
  assistingOf,
  describeOfficer,
  fromRecord,
  maxAssisting,
  removeAssisting,
  reportingOf,
  setAnswering,
  setReporting,
  setTransporting,
  toOfficersRequest,
  transportingOf,
  type StagedOfficer,
} from './officers';

const kept = (over: Partial<OfficerOfRecord>): OfficerOfRecord => ({
  id: 'x',
  role: 'Assisting',
  userId: null,
  name: 'Someone',
  badgeNumber: null,
  otherAgency: null,
  ...over,
});

const oscar = { userId: 'u-oscar', name: 'Oscar Officer', badgeNumber: '1234' };
const olga = { userId: 'u-olga', name: 'Olga Officer', badgeNumber: null };
const trooper = { userId: null, name: 'Tom Trooper', badgeNumber: 'T-5', otherAgency: 'Texas DPS' };

describe('officers of record', () => {
  it('reads the report’s officers with the reporting officer first', () => {
    const list = fromRecord([
      kept({ role: 'Assisting', name: 'Tom Trooper', otherAgency: 'Texas DPS' }),
      kept({ role: 'Reporting', userId: 'u-oscar', name: 'Oscar Officer', badgeNumber: '1234' }),
    ]);
    expect(list.map((o) => o.role)).toEqual(['Reporting', 'Assisting']);
    expect(fromRecord(undefined)).toEqual([]);
  });

  it('describes an officer as the print does', () => {
    expect(describeOfficer(oscar)).toBe('Oscar Officer (#1234)');
    expect(describeOfficer(olga)).toBe('Olga Officer');
    expect(describeOfficer(trooper)).toBe('Tom Trooper (#T-5), Texas DPS');
  });

  it('makes an assisting officer the reporting officer without naming them twice', () => {
    let list: StagedOfficer[] = setReporting([], oscar);
    list = addAssisting(list, olga);
    list = addAssisting(list, trooper);
    list = setReporting(list, olga);
    expect(reportingOf(list)?.userId).toBe('u-olga');
    expect(assistingOf(list).map((o) => o.name)).toEqual(['Tom Trooper']);
  });

  it('adds no one twice and no more than the most a report lists', () => {
    let list: StagedOfficer[] = setReporting([], oscar);
    expect(addAssisting(list, oscar)).toEqual(list);
    for (let i = 0; i < maxAssisting + 2; i++)
      list = addAssisting(list, { userId: null, name: `Helper ${i}`, otherAgency: 'SO' });
    expect(assistingOf(list)).toHaveLength(maxAssisting);
  });

  it('adds the same officer of another agency once, however the name is typed', () => {
    const list = addAssisting(setReporting([], oscar), trooper);
    const again = { userId: null, name: ' tom  TROOPER ', otherAgency: 'texas dps', badgeNumber: 't-5' };
    expect(addAssisting(list, again)).toEqual(list);
    expect(assistingOf(addAssisting(list, { ...again, badgeNumber: 'T-6' }))).toHaveLength(2);
  });

  it('takes an assisting officer off by their place and keeps the reporting officer', () => {
    const list = addAssisting(addAssisting(setReporting([], oscar), olga), trooper);
    const after = removeAssisting(list, 0);
    expect(after.map((o) => o.name)).toEqual(['Oscar Officer', 'Tom Trooper']);
  });

  it('sends an agency user by id alone and an officer of another agency by what was typed', () => {
    const list = addAssisting(setReporting([], oscar), trooper);
    expect(toOfficersRequest(list)).toEqual([
      { role: 'Reporting', userId: 'u-oscar' },
      { role: 'Assisting', name: 'Tom Trooper', otherAgency: 'Texas DPS', badgeNumber: 'T-5' },
    ]);
  });
});

describe('an arrest’s officers of record', () => {
  const arresting = (list: StagedOfficer[] = []) => setAnswering(list, oscar, 'Arresting');

  it('reads the arrest’s officers in their parts’ order: arresting, transporting, assisting', () => {
    const list = fromRecord([
      kept({ role: 'Assisting', name: 'Tom Trooper', otherAgency: 'Texas DPS' }),
      kept({ role: 'Transporting', userId: 'u-olga', name: 'Olga Officer' }),
      kept({ role: 'Arresting', userId: 'u-oscar', name: 'Oscar Officer' }),
    ]);
    expect(list.map((o) => o.role)).toEqual(['Arresting', 'Transporting', 'Assisting']);
  });

  it('lets the arresting officer drive the arrestee in too, and keeps the driver when the arresting officer changes', () => {
    let list = setTransporting(arresting(), oscar);
    expect(list.map((o) => `${o.role}:${o.name}`)).toEqual(['Arresting:Oscar Officer', 'Transporting:Oscar Officer']);
    list = setAnswering(list, olga, 'Arresting');
    expect(list.map((o) => `${o.role}:${o.name}`)).toEqual(['Arresting:Olga Officer', 'Transporting:Oscar Officer']);
  });

  it('moves an assisting officer named as the driver rather than naming them twice, typed or from the agency', () => {
    let list = addAssisting(addAssisting(arresting(), olga), trooper);
    list = setTransporting(list, { ...trooper, name: 'TOM  trooper' });
    expect(transportingOf(list)?.name).toBe('TOM  trooper');
    expect(assistingOf(list).map((o) => o.name)).toEqual(['Olga Officer']);
    list = setTransporting(list, olga);
    expect(transportingOf(list)?.userId).toBe('u-olga');
    expect(assistingOf(list)).toEqual([]);
  });

  it('adds no assisting officer already named as the driver, takes the driver off, and keeps them when one assisting goes', () => {
    let list = addAssisting(setTransporting(arresting(), olga), trooper);
    expect(addAssisting(list, olga)).toEqual(list);
    expect(removeAssisting(list, 0).map((o) => o.role)).toEqual(['Arresting', 'Transporting']);
    list = setTransporting(list, null);
    expect(list.map((o) => o.role)).toEqual(['Arresting', 'Assisting']);
  });

  it('sends each part by its role', () => {
    const list = addAssisting(setTransporting(arresting(), trooper), olga);
    expect(toOfficersRequest(list)).toEqual([
      { role: 'Arresting', userId: 'u-oscar' },
      { role: 'Transporting', name: 'Tom Trooper', otherAgency: 'Texas DPS', badgeNumber: 'T-5' },
      { role: 'Assisting', userId: 'u-olga' },
    ]);
  });
});
