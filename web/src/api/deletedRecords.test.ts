import { QueryClient } from '@tanstack/react-query';
import { unlessDeleted } from './deletedRecords';

it('turns a sub-read off once the cached record is deleted, read when the fetch is decided', () => {
  const client = new QueryClient();
  const key = ['things', 'detail', 't1'];
  const enabled = unlessDeleted(client, key);
  expect(enabled()).toBe(true); // nothing cached yet: the record's own read decides
  client.setQueryData(key, { id: 't1', isDeleted: false });
  expect(enabled()).toBe(true);
  client.setQueryData(key, { id: 't1', isDeleted: true });
  expect(enabled()).toBe(false);
});
