// The one way a screen saves the user's own settings (roadmap 3.11): the navigation's Theme and Density, and My settings.
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { agencySettingsQuery } from './agency';
import { mySettingsQuery, myShortcuts, setMySettings, type MySettingChange, type MySettings } from './mySettings';

/** What each such save is filed under, for whoever listens for one made elsewhere (layout/DisplayPreferences.tsx). */
export const mySettingsMutation = ['me', 'settings', 'save'] as const;

export function useSaveMySettings({
  onSaved,
  onRefused,
}: {
  onSaved?: (saved: MySettings, changes: MySettingChange[]) => void;
  onRefused?: (error: unknown, changes: MySettingChange[]) => void;
} = {}) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: mySettingsMutation,
    mutationFn: setMySettings,
    // One after another, so the last choice made is the last one saved.
    scope: { id: 'my-settings' },
    // Offline, a save fails and is said, where the default would hold it back unsaid until the browser is online again.
    networkMode: 'always',
    // A read already on its way would answer with what was there before.
    onMutate: () => queryClient.cancelQueries({ queryKey: mySettingsQuery.queryKey }),
    onSuccess: (saved, changes) => {
      queryClient.setQueryData(mySettingsQuery.queryKey, saved);
      // The shortcuts every screen listens for are part of the agency settings' answer.
      if (changes.some((c) => myShortcuts.some((s) => s.key === c.key)))
        void queryClient.invalidateQueries({ queryKey: agencySettingsQuery.queryKey });
      onSaved?.(saved, changes);
    },
    onError: (error, changes) => {
      // What is there now may be why: another device's change, or a lock placed since it was read.
      void queryClient.invalidateQueries({ queryKey: mySettingsQuery.queryKey });
      onRefused?.(error, changes);
    },
  });
}
