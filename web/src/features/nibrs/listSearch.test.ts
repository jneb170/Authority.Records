// The work queue's URL: a bad value falls back to its default, and each tab asks for its status.
import { nibrsQueueSearch, toQueueParams, withDefaults } from './listSearch';

describe('the NIBRS work queue search parameters', () => {
  it('defaults to every report, the first page, 50 a page', () => {
    const view = withDefaults(nibrsQueueSearch.parse({}));
    expect(view).toEqual({ tab: 'all', page: 1, size: 50 });
    expect(toQueueParams(view)).toEqual({ status: undefined, page: 1, size: 50 });
  });

  it('asks each tab for its status', () => {
    expect(toQueueParams(withDefaults(nibrsQueueSearch.parse({ queue: 'resubmit', page: 2, size: 25 })))).toEqual({
      status: 'ChangedSinceAcceptance',
      page: 2,
      size: 25,
    });
    expect(toQueueParams(withDefaults(nibrsQueueSearch.parse({ queue: 'delete' })))).toMatchObject({
      status: 'DeletionNeeded',
    });
  });

  it('drops a value it does not know rather than send it', () => {
    // "all" is the default, never written; a status the queue does not hold, a page below 1, or a size the pager does
    // not offer would be a 400.
    expect(withDefaults(nibrsQueueSearch.parse({ queue: 'all', page: 0, size: 7 }))).toEqual({
      tab: 'all',
      page: 1,
      size: 50,
    });
    expect(withDefaults(nibrsQueueSearch.parse({ queue: 'Deleted', page: 'x' }))).toEqual({
      tab: 'all',
      page: 1,
      size: 50,
    });
  });
});
