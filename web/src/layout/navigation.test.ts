import { visibleNavigation } from './navigation';

describe('visibleNavigation', () => {
  const labels = (perms: string[], demo = false) =>
    visibleNavigation(perms, demo).flatMap((s) => s.entries.map((e) => e.label));

  it('shows an entry for any of its permissions and drops empty sections', () => {
    expect(labels(['incident.read'])).toEqual(['Incidents']);
    expect(visibleNavigation(['incident.read'], false).map((s) => s.title)).toEqual(['Operations']);
    expect(labels(['charge.seed'])).toEqual(['Charges']);
  });

  it('shows Test data only where the demo is offered, as the Blazor menu does', () => {
    expect(labels(['demo.test-data'], false)).toEqual([]);
    expect(labels(['demo.test-data'], true)).toEqual(['Test data']);
  });

  it('shows Property only to a user who may read the property index, never for writing it alone', () => {
    expect(labels(['property.read'])).toEqual(['Property']);
    expect(labels(['property.write', 'property.delete', 'records.write'])).not.toContain('Property');
  });
});
