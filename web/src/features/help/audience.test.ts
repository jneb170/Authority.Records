import { afterEach, describe, expect, it } from 'vitest';
import { Permissions } from '../../auth/permissions';
import { visibleNavigation } from '../../layout/navigation';
import { entryOf, isWorkOf } from './audience';
import { cameFrom, forgetScreen, noteScreen } from './cameFrom';
import { helpTasks, taskAt } from './guides';

const entriesFor = (permissions: string[]) => visibleNavigation(permissions, false).flatMap((s) => s.entries);
const task = (address: string) => {
  const found = taskAt(address);
  if (!found) throw new Error(address);
  return found;
};

describe('whose work a Help task is', () => {
  it('is everybody’s when it starts from no menu entry', () => {
    expect(isWorkOf(task('officer-get-around'), [], [])).toBe(true);
  });

  it('follows the menu entry it starts from and the permission it needs besides', () => {
    const reader = [Permissions.incidentRead];
    const writer = [Permissions.incidentRead, Permissions.incidentWrite];
    expect(isWorkOf(task('officer-start-a-report'), entriesFor(reader), reader)).toBe(false);
    expect(isWorkOf(task('officer-start-a-report'), entriesFor(writer), writer)).toBe(true);
    expect(isWorkOf(task('administrator-add-a-user'), entriesFor(writer), writer)).toBe(false);
  });

  // Reviewers, investigators and evidence staff found nothing of theirs before these were written.
  it('gives a reviewer, an investigator and a custodian of evidence tasks of their own, by what each may do', () => {
    const yoursWith = (permissions: string[]) =>
      helpTasks
        .filter((t) => t.needs !== undefined && isWorkOf(t, entriesFor(permissions), permissions))
        .map((t) => t.address);
    expect(yoursWith([Permissions.incidentRead, Permissions.incidentApprove])).toEqual(['supervisor-review-a-report']);
    expect(yoursWith([Permissions.fieldContactRead, Permissions.fieldContactReview])).toEqual([
      'supervisor-review-field-contacts',
    ]);
    expect(yoursWith([Permissions.fieldContactRead, Permissions.fieldContactWrite])).toEqual([
      'officer-record-a-field-contact',
    ]);
    expect(yoursWith([Permissions.incidentRead, Permissions.caseRead, Permissions.caseWork])).toEqual([
      'investigator-work-a-case',
      'investigator-file-with-the-prosecutor',
    ]);
    expect(yoursWith([Permissions.incidentRead, Permissions.caseRead, Permissions.caseSupervise])).toContain(
      'supervisor-screen-new-cases',
    );
    expect(yoursWith([Permissions.incidentRead, Permissions.evidenceIntake])).toEqual([
      'evidence-take-an-item-into-evidence',
    ]);
    expect(yoursWith([Permissions.evidenceRead, Permissions.evidenceCustody])).toEqual(['evidence-keep-custody']);
  });

  it('is nobody’s while the agency has its screen switched off', () => {
    const checker = [Permissions.incidentRead, Permissions.incidentRecordsCheck];
    expect(isWorkOf(task('clerk-check-approved-reports'), entriesFor(checker), checker)).toBe(false);
    const on = visibleNavigation(checker, false, ['recordsReview']).flatMap((s) => s.entries);
    expect(isWorkOf(task('clerk-check-approved-reports'), on, checker)).toBe(true);
  });
});

describe('the screen somebody came to Help from', () => {
  afterEach(forgetScreen);

  it('is the last screen that was not Help', () => {
    expect(cameFrom()).toBeUndefined();
    noteScreen('/citations/new', {});
    noteScreen('/help', {});
    noteScreen('/help/officer-write-a-citation', {});
    expect(cameFrom()?.pathname).toBe('/citations/new');
  });

  it('belongs to the menu entry it is under, where the menu shows the person one', () => {
    const entries = entriesFor([Permissions.citationRead]);
    expect(entryOf({ pathname: '/citations/new', search: {} }, entries)?.label).toBe('Citations');
    expect(entryOf({ pathname: '/arrests', search: {} }, entries)).toBeUndefined();
    expect(entryOf(undefined, entries)).toBeUndefined();
  });
});
