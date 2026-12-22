import { QueryClient } from '@tanstack/react-query';
import { agencySettingsQuery } from '../../api/agency';
import { mySettingsQuery } from '../../api/mySettings';
import { refreshRegionSettings, type RegionAgency, type RegionSetting } from './api';
import {
  agencySummary,
  agencyGroups,
  asKept,
  byArea,
  canonical,
  changeLines,
  lockName,
  savedNotice,
  shown,
} from './regionSettings';

const agency = (name: string, use: RegionAgency['use'], regionValueRefused = false): RegionAgency => ({
  agencyId: name,
  name,
  use,
  regionValueRefused,
});

const idle: RegionSetting = {
  key: 'SessionIdleLockMinutes',
  area: 'Sign-in and sessions',
  title: 'Idle lock (minutes)',
  description: '',
  kind: 'WholeNumber',
  minimum: 5,
  maximum: 30,
  allowedValues: [],
  legalBasis: null,
  defaultValue: '30',
  value: '20',
  locked: true,
  canLock: true,
  lockMeans: 'Limit',
  stricter: 'Lower',
  problem: null,
  agencies: [],
};
const closeRule: RegionSetting = {
  ...idle,
  key: 'MustCloseAllArrests',
  area: 'Incidents',
  title: 'Arrests closed before the incident',
  kind: 'Choice',
  allowedValues: [
    { code: 'On', label: 'On: close the arrests first' },
    { code: 'Off', label: 'Off: not asked for' },
  ],
  defaultValue: 'Off',
  value: null,
  locked: false,
  lockMeans: 'Fixed',
  stricter: null,
};

describe('what the page says about the agencies', () => {
  it('puts every agency in one group, and leaves the empty groups out', () => {
    const s = {
      ...idle,
      agencies: [
        agency('Plano', 'Inherited'),
        agency('Allen', 'Own'),
        agency('Frisco', 'OwnLockedOut'),
        agency('Hobbs', 'Inherited', true),
        agency('Clovis', 'Own', true),
      ],
    };
    expect(agencyGroups(s).map((g) => g.agencies.map((a) => a.name))).toEqual([
      ['Plano'],
      ['Allen'],
      ['Frisco'],
      ['Hobbs', 'Clovis'],
    ]);
    expect(agencySummary(s)).toBe(
      '5 agencies: 1 uses the region’s value, 1 uses its own, 1 has its own, kept but not used while the lock stands, ' +
        '2 are not reached by the region’s value: their state or their default is stricter',
    );
  });

  it('says the default is used where the region has no value, and that there is no agency', () => {
    expect(agencySummary({ ...closeRule, agencies: [agency('Plano', 'Inherited')] })).toBe(
      '1 agency, which uses the default',
    );
    expect(agencySummary(closeRule)).toBe('The region has no active agency yet.');
  });
});

describe('what a change says', () => {
  const to = (value: string | null, locked = false) => ({ value, locked });

  it('names the values by their labels, and the lock both ways', () => {
    expect(changeLines(closeRule, to(null), to('On', true))).toEqual([
      'The region’s value becomes “On: close the arrests first”. It has none now.',
      'It is locked: no agency can use a value of its own.',
    ]);
    expect(changeLines(idle, to('20', true), to('20'))).toEqual([
      'The region’s value stays 20.',
      'The limit is lifted: each agency may use its own value.',
    ]);
    expect(changeLines(idle, to('20', true), to('15', true))).toEqual([
      'The region’s value changes from 20 to 15.',
      'It stays a limit: an agency may set a lower value, never a looser one.',
    ]);
  });

  // PR 9a: a person may have a shortcut of their own, and the lock stops that too.
  it('says that a lock on a shortcut reaches the people who chose their own', () => {
    const keys: RegionSetting = { ...closeRule, kind: 'KeyCombination', allowedValues: [] };
    expect(changeLines(keys, to('Alt+G'), to('Alt+G', true))).toEqual([
      'The region’s value stays Alt+G.',
      'It is locked: no agency can use a value of its own. Neither can anybody who chose a shortcut for themselves.',
    ]);
    expect(changeLines(keys, to('Alt+G', true), to('Alt+G'))[1]).toBe(
      'The lock is lifted: each agency may use its own value. So may each person who chose a shortcut for themselves.',
    );
  });

  it('takes an unlocked default as no value of the region, and a locked one as a value', () => {
    expect(asKept(idle, { value: '30', locked: false })).toEqual(to(null));
    expect(asKept(idle, { value: '30', locked: true })).toEqual(to('30', true));
    expect(changeLines(idle, to('20', true), to(null))).toEqual([
      'The region’s value, 20, is taken away. An agency with none of its own uses the default, 30.',
      'The limit is lifted: each agency may use its own value.',
    ]);
    expect(changeLines(idle, to(null), to(null))).toEqual(['The region has no value of its own to take away.']);
  });

  it('reads what was typed as the server stores it, and leaves what it cannot read', () => {
    expect(asKept(idle, { value: canonical(idle, ' 030 '), locked: false })).toEqual(to(null));
    expect(canonical(idle, 'ten')).toBe('ten');
    const keys: RegionSetting = { ...idle, kind: 'KeyCombination' };
    expect(['alt+n', 'shift + ctrl+s', 'f2', 'esc'].map((v) => canonical(keys, v))).toEqual([
      'Alt+N',
      'Ctrl+Shift+S',
      'F2',
      'Escape',
    ]);
    expect(['Meta+N', 'Alt+Alt+N', 'Alt+', 'F13'].map((v) => canonical(keys, v))).toEqual([
      'Meta+N',
      'Alt+Alt+N',
      'Alt+',
      'F13',
    ]);
  });

  it('says what was saved', () => {
    expect(savedNotice(idle, to('15', true))).toBe('Idle lock (minutes) is 15 for the region, as a limit.');
    expect(savedNotice(closeRule, to('On', true))).toMatch(/, locked\.$/);
    expect(savedNotice(idle, to('15'))).toMatch(/Agencies may set their own\.$/);
    expect(savedNotice({ ...closeRule, canLock: false }, to('On'))).toMatch(/for the region\.$/);
    expect(savedNotice(idle, to(null))).toMatch(/taken away\.$/);
  });
});

it('keeps the server order of areas and settings, and names each lock', () => {
  const again = { ...idle, key: 'SessionAbsoluteLimitHours' };
  expect(byArea([idle, closeRule, again]).map((a) => [a.area, a.settings.map((s) => s.key)])).toEqual([
    ['Sign-in and sessions', ['SessionIdleLockMinutes', 'SessionAbsoluteLimitHours']],
    ['Incidents', ['MustCloseAllArrests']],
  ]);
  expect(lockName(idle)).toBe('Limit for every agency');
  expect(lockName(closeRule)).toBe('Locked for every agency');
  expect(shown(closeRule, null)).toBe('None');
});

// Read a moment ago for the shell, and good for some minutes: a lock would not be on My settings until then.
it('has the administrator’s own page and agency settings read again after a change', async () => {
  const client = new QueryClient();
  const keys = [['region', 'settings'], agencySettingsQuery.queryKey, mySettingsQuery.queryKey];
  for (const key of keys) client.setQueryData(key, {});
  await refreshRegionSettings(client);
  expect(keys.map((key) => client.getQueryState(key)?.isInvalidated)).toEqual([true, true, true]);
});
