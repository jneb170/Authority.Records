// The signed-in user's own settings as the server answers them, for tests: nothing chosen unless a test says otherwise.
import { QueryClient } from '@tanstack/react-query';
import { mySettingsQuery, type MySetting, type MySettings } from '../api/mySettings';
import { recordLists, type RecordList } from '../lists/recordLists';

const defaults: Record<string, string> = {
  Density: 'auto',
  HomeCaseQueues: 'Automatic',
  HomeNewButtons: 'Automatic',
  HomeNumbers: 'Automatic',
  HomeRecordsWork: 'Automatic',
  HomeReviewWork: 'Automatic',
  HotkeyModify: 'F2',
  HotkeyNew: 'Alt+N',
  HotkeyRelease: 'Escape',
  HotkeySave: 'Alt+S',
  StartingScreen: 'Home',
  Theme: 'system',
  ...Object.fromEntries(
    recordLists.flatMap(({ columnsKey, filterKey, filters }: RecordList) => [
      [columnsKey, 'None'],
      ...(filterKey && filters?.[0] ? [[filterKey, filters[0].id]] : []),
    ]),
  ),
};

/** What a test says of one setting: a string is the user's own value, in use; anything else is laid over what they are given. */
export type Said = string | Partial<MySetting>;

export function mySettingsOf(said: Record<string, Said> = {}, canSave = true): MySettings {
  return {
    canSave,
    settings: Object.entries(defaults).map(([key, value]) => {
      const given: MySetting = {
        key,
        value,
        source: 'Default',
        lockedBy: null,
        ownValue: null,
        inheritedValue: value,
        inheritedSource: 'Default',
        keysTakenBy: null,
      };
      const own = said[key];
      if (own === undefined) return given;
      return typeof own === 'string' ? { ...given, value: own, source: 'User', ownValue: own } : { ...given, ...own };
    }),
  };
}

/** A query client that already holds the user's settings, for a list route's `beforeLoad`, which reads them (lists/listSettings.ts). */
export function clientWithMySettings(mine: MySettings = mySettingsOf({})) {
  const client = new QueryClient();
  client.setQueryData(mySettingsQuery.queryKey, mine);
  return client;
}
