// Which groups of the menu each person keeps open and which folded, remembered on this device. Only what they folded or
// opened themselves is kept, by the group's title: any other group is as `menuGroups` starts it. The pages the host still
// serves read and write the same value (Modules.Records.UI/wwwroot/js/menu.js), so a group is the same on both.
import { deviceChoice } from './deviceChoice';
import type { NavGroup } from './navigation';

/** The host's menu.js uses the same key. */
const folds = deviceChoice('ar.menu.');

function choicesIn(text: string): Readonly<Record<string, unknown>> {
  try {
    const value: unknown = JSON.parse(text);
    return typeof value === 'object' && value !== null ? (value as Record<string, unknown>) : {};
  } catch {
    return {};
  }
}

export function useMenuFolds(userId: string) {
  const choices = choicesIn(folds.useChoice(userId));
  return {
    isOpen: (group: NavGroup): boolean => {
      const choice = Object.hasOwn(choices, group.title) ? choices[group.title] : undefined;
      return typeof choice === 'boolean' ? choice : group.openAtFirst;
    },
    setOpen: (group: NavGroup, open: boolean) =>
      folds.write(userId, JSON.stringify({ ...choicesIn(folds.read(userId)), [group.title]: open })),
  };
}
