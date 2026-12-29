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
      'officer-change-a-record',
      'officer-record-a-field-contact',
    ]);
    expect(yoursWith([Permissions.incidentRead, Permissions.caseRead, Permissions.caseWork])).toEqual([
      'officer-add-to-an-approved-report',
      'investigator-work-a-case',
      'investigator-file-with-the-prosecutor',
    ]);
    expect(yoursWith([Permissions.incidentRead, Permissions.caseRead, Permissions.caseSupervise])).toContain(
      'supervisor-screen-new-cases',
    );
    expect(yoursWith([Permissions.incidentRead, Permissions.evidenceIntake])).toEqual([
      'officer-use-a-barcode-scanner',
      'evidence-take-an-item-into-evidence',
    ]);
    expect(yoursWith([Permissions.evidenceRead, Permissions.evidenceCustody])).toEqual([
      'officer-use-a-barcode-scanner',
      'evidence-keep-custody',
      'evidence-scan-tags-and-shelf-labels',
    ]);
  });

  // The menu shows these entries to people who only read there: the task must ask for what its steps do.
  it('offers no writing to somebody who only reads', () => {
    const readers = Object.values(Permissions).filter((p) => p.endsWith('.read') || p === Permissions.nibrsReport);
    expect(helpTasks.filter((t) => isWorkOf(t, entriesFor(readers), readers)).map((t) => t.address)).toEqual([
      'officer-get-around',
      'officer-your-sign-in',
      'officer-find-a-record',
      'clerk-work-the-nibrs-queue',
      'administrator-check-the-audit-log',
    ]);
  });

  it('gives each part of the records desk’s work to whoever may do that part', () => {
    const is = (address: string, ...permissions: string[]) =>
      isWorkOf(task(address), entriesFor(permissions), permissions);
    expect(is('clerk-log-a-records-request', Permissions.releaseRead, Permissions.releaseWrite)).toBe(true);
    expect(is('clerk-release-a-copy', Permissions.releaseRead, Permissions.releaseWrite)).toBe(false);
    expect(is('clerk-release-a-copy', Permissions.releaseRead, Permissions.releaseIssue)).toBe(true);
    expect(is('clerk-send-the-monthly-nibrs-file', Permissions.nibrsReport, Permissions.nibrsSubmit)).toBe(true);
    expect(is('clerk-keep-warrants-current', Permissions.warrantRead, Permissions.warrantServe)).toBe(true);
  });

  it('gives a supplement to whoever works the case too, not only to writers of reports', () => {
    const supervisesCases = [Permissions.incidentRead, Permissions.caseSupervise];
    const address = 'officer-add-to-an-approved-report';
    expect(isWorkOf(task(address), entriesFor(supervisesCases), supervisesCases)).toBe(true);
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
