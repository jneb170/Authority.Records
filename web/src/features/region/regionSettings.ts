// What the region settings screen says about a setting (roadmap 3.11, D7 to D9), kept apart from the screen so the words
// are tested on their own. The server decides every value, lock and effect; nothing here does.
import type { RegionAgency, RegionSetting } from './api';

/** A region's value and lock, or none (`value` null), as one state of a setting. */
export interface Held {
  value: string | null;
  locked: boolean;
}

export const heldNow = (s: RegionSetting): Held => ({ value: s.value, locked: s.locked });

export const sameHeld = (a: Held, b: Held) => a.value === b.value && a.locked === b.locked;

const modifiers = ['Ctrl', 'Alt', 'Shift'];

/** A shortcut as the server stores it (HotkeyRules.Normalize); one it could not read is left as typed, for it to refuse. */
function canonicalKeys(typed: string): string {
  const parts = typed.split('+').map((p) => p.trim());
  const key = parts.pop() ?? '';
  const held = parts.map((p) => modifiers.find((m) => m.toLowerCase() === p.toLowerCase()));
  if (held.includes(undefined) || new Set(held).size !== held.length) return typed;
  const name = /^([a-z0-9]|f[1-9]|f1[0-2])$/i.test(key) ? key.toUpperCase() : /^esc(ape)?$/i.test(key) ? 'Escape' : '';
  return name ? [...modifiers.filter((m) => held.includes(m)), name].join('+') : typed;
}

/** What was typed, written as the server stores it, so "030" or "alt+n" is known for the default it is. */
export function canonical(s: RegionSetting, typed: string): string {
  const value = typed.trim();
  if (s.kind === 'WholeNumber') return /^[+-]?\d+$/.test(value) ? String(Number(value)) : value;
  return s.kind === 'KeyCombination' ? canonicalKeys(value) : value;
}

/**
 * What the region ends up holding: an unlocked value equal to the product's default is none, as the server keeps it (D36),
 * so the review says it goes, not that it becomes the default.
 */
export const asKept = (s: RegionSetting, wanted: { value: string; locked: boolean }): Held =>
  !wanted.locked && wanted.value === s.defaultValue ? { value: null, locked: false } : wanted;

/** A value as a person reads it: a choice by its label, anything else as it is stored. */
export function shown(s: RegionSetting, value: string | null): string {
  if (value === null) return 'None';
  return s.allowedValues.find((c) => c.code === value)?.label ?? value;
}

/** The same inside a sentence: a choice's label is a phrase of its own, so it is quoted. */
const quoted = (s: RegionSetting, value: string | null) =>
  s.allowedValues.some((c) => c.code === value) ? `“${shown(s, value)}”` : shown(s, value);

/** The settings by area, in the order the server lists them. */
export function byArea(settings: readonly RegionSetting[]): { area: string; settings: RegionSetting[] }[] {
  const areas: { area: string; settings: RegionSetting[] }[] = [];
  for (const s of settings) {
    const group = areas.find((a) => a.area === s.area);
    if (group) group.settings.push(s);
    else areas.push({ area: s.area, settings: [s] });
  }
  return areas;
}

/** What the lock on a setting is called: a limit lets an agency be stricter, a plain lock lets it choose nothing. */
export const lockName = (s: RegionSetting) =>
  s.lockMeans === 'Limit' ? 'Limit for every agency' : 'Locked for every agency';

/** Which way a limit may still go: "lower" or "higher". */
export const stricterWord = (s: RegionSetting) => (s.stricter === 'Higher' ? 'higher' : 'lower');

export interface AgencyGroup {
  /** Reads after a count: "3 use the region's value". */
  one: string;
  many: string;
  agencies: RegionAgency[];
}

/** The region's agencies by which value each uses; every agency is in one group, and an empty group is left out. */
export function agencyGroups(s: RegionSetting): AgencyGroup[] {
  const refused = s.agencies.filter((a) => a.regionValueRefused);
  const rest = s.agencies.filter((a) => !a.regionValueRefused);
  const using = (use: RegionAgency['use']) => rest.filter((a) => a.use === use);
  const inherited =
    s.value === null
      ? { one: 'uses the default', many: 'use the default' }
      : { one: 'uses the region’s value', many: 'use the region’s value' };
  return [
    { ...inherited, agencies: using('Inherited') },
    { one: 'uses its own', many: 'use their own', agencies: using('Own') },
    {
      one: 'has its own, kept but not used while the lock stands',
      many: 'have their own, kept but not used while the lock stands',
      agencies: using('OwnLockedOut'),
    },
    {
      one: 'is not reached by the region’s value: its state or its default is stricter',
      many: 'are not reached by the region’s value: their state or their default is stricter',
      agencies: refused,
    },
  ].filter((g) => g.agencies.length > 0);
}

/** "3 agencies: 2 use the region's value, 1 uses its own". */
export function agencySummary(s: RegionSetting): string {
  const total = s.agencies.length;
  if (total === 0) return 'The region has no active agency yet.';
  const groups = agencyGroups(s);
  if (total === 1) return `1 agency, which ${groups[0]?.one}`;
  return `${total} agencies: ${groups.map((g) => `${g.agencies.length} ${g.agencies.length === 1 ? g.one : g.many}`).join(', ')}`;
}

/** What a change does to the region's value and lock, one sentence each, from what the region holds now. */
export function changeLines(s: RegionSetting, from: Held, to: Held): string[] {
  const lines: string[] = [];
  // The one kind of value a region sets that a person may have one of their own over (PR 9a).
  const people = s.kind === 'KeyCombination';
  const fallback = s.defaultValue === null ? 'the default' : `the default, ${quoted(s, s.defaultValue)}`;
  if (to.value === null)
    lines.push(
      from.value === null
        ? 'The region has no value of its own to take away.'
        : from.value === s.defaultValue
          ? `The region stops holding ${quoted(s, from.value)}, which is also the default.`
          : `The region’s value, ${quoted(s, from.value)}, is taken away. An agency with none of its own uses ${fallback}.`,
    );
  else if (from.value === null) lines.push(`The region’s value becomes ${quoted(s, to.value)}. It has none now.`);
  else if (from.value === to.value) lines.push(`The region’s value stays ${quoted(s, to.value)}.`);
  else lines.push(`The region’s value changes from ${quoted(s, from.value)} to ${quoted(s, to.value)}.`);

  if (from.locked && !to.locked)
    lines.push(
      `The ${s.lockMeans === 'Limit' ? 'limit' : 'lock'} is lifted: each agency may use its own value.${
        people ? ' So may each person who chose a shortcut for themselves.' : ''
      }`,
    );
  else if (to.locked)
    lines.push(
      `${from.locked ? 'It stays' : 'It is'} ${
        s.lockMeans === 'Limit'
          ? `a limit: an agency may set a ${stricterWord(s)} value, never a looser one.`
          : `locked: no agency can use a value of its own.${
              people ? ' Neither can anybody who chose a shortcut for themselves.' : ''
            }`
      }`,
    );
  return lines;
}

/** What the page says once a change is saved. */
export function savedNotice(s: RegionSetting, to: Held): string {
  if (to.value === null) return `${s.title}: the region’s value is taken away.`;
  const value = `${s.title} is ${quoted(s, to.value)} for the region`;
  if (!s.canLock) return `${value}.`;
  return to.locked
    ? `${value}, ${s.lockMeans === 'Limit' ? 'as a limit' : 'locked'}.`
    : `${value}. Agencies may set their own.`;
}
