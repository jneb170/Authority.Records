// The Theme and Density controls in the navigation, and the user's defaults for them (roadmap 3.11, D26). A choice always
// applies on this device; it is also kept on the server as the user's default, for a device where they have chosen nothing,
// unless they tick "Only on this device" or use the shared demo account, which keeps nothing (D27).
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Monitor, Moon, Sun } from 'lucide-react';
import {
  myDensityKey,
  mySettingsQuery,
  mySettingValue,
  myThemeKey,
  setMySettings,
  type MySettingChange,
} from '../api/mySettings';
import { ApiProblem, ProblemCodes } from '../api/problems';
import { Button } from '../components/Button';
import { CheckboxField, SelectField } from '../components/fields';
import { StatusMessage } from '../components/StatusMessage';
import {
  setDefaults,
  setDensity,
  setTheme,
  usePreferences,
  type DensityChoice,
  type ThemeChoice,
} from '../theme/preferences';
import styles from './DisplayPreferences.module.css';

const without = (changes: MySettingChange[], taken: MySettingChange[]) =>
  changes.filter((c) => !taken.some((t) => t.key === c.key));

/** Reads the user's defaults and puts them in use, and saves a new one. For the shell, which is on every signed-in page. */
export function useDisplayDefaults() {
  const queryClient = useQueryClient();
  const { data } = useQuery(mySettingsQuery);
  const [onlyHere, setOnlyHere] = useState(false);
  const [unsaved, setUnsaved] = useState<{ changes: MySettingChange[]; error: unknown }>();

  useEffect(() => {
    if (data) setDefaults(mySettingValue(data, myThemeKey), mySettingValue(data, myDensityKey));
  }, [data]);

  /** These are settled: saved, or for this device alone now. */
  const forget = (changes: MySettingChange[]) =>
    setUnsaved((before) => {
      const left = without(before?.changes ?? [], changes);
      return before && left.length > 0 ? { ...before, changes: left } : undefined;
    });

  const { mutate, isPending } = useMutation({
    mutationFn: setMySettings,
    // One after another, so the last choice made is the last one saved.
    scope: { id: 'my-settings' },
    // Offline, a save fails and is said, where the default would hold it back unsaid until the browser is online again.
    networkMode: 'always',
    // A read already on its way would answer with what was there before.
    onMutate: () => queryClient.cancelQueries({ queryKey: mySettingsQuery.queryKey }),
    onSuccess: (saved, changes) => {
      queryClient.setQueryData(mySettingsQuery.queryKey, saved);
      forget(changes);
    },
    onError: (error, changes) => {
      setUnsaved((before) => ({ changes: [...without(before?.changes ?? [], changes), ...changes], error }));
      void queryClient.invalidateQueries({ queryKey: mySettingsQuery.queryKey });
    },
  });

  return {
    /** False for the shared demo account. True until the server has said, which refuses a save it does not keep. */
    canSave: data?.canSave ?? true,
    onlyHere,
    setOnlyHere,
    /** A choice made on this device a moment ago: the user's default too, unless it is for this device alone. */
    chosen: (change: MySettingChange) => {
      if (data?.canSave === false) return;
      if (onlyHere) forget([change]);
      else mutate([change]);
    },
    unsaved,
    saveAgain: (settled: { onSuccess: () => void; onError: () => void }) => unsaved && mutate(unsaved.changes, settled),
    isSaving: isPending,
  };
}

/** Why a default was not saved, and what is so meanwhile. */
function whyUnsaved(error: unknown) {
  if (!(error instanceof ApiProblem)) return 'It is changed on this device. The server could not be reached.';
  if (error.code === ProblemCodes.concurrency)
    return 'It is changed on this device. Another device of yours changed your default at the same moment: try again to use this one instead.';
  return `It is changed on this device. ${error.problem.detail ?? ''}`.trim();
}

const themeIcons: Record<ThemeChoice, ReactNode> = {
  system: <Monitor aria-hidden="true" />,
  light: <Sun aria-hidden="true" />,
  dark: <Moon aria-hidden="true" />,
};

export function DisplayPreferences({ display }: { display: ReturnType<typeof useDisplayDefaults> }) {
  const { theme, density } = usePreferences();
  const { canSave, onlyHere, setOnlyHere, unsaved, saveAgain, isSaving } = display;
  const group = useRef<HTMLDivElement>(null);
  const warning = useRef<HTMLDivElement>(null);
  // What a second try came to, for a screen reader: the message goes, or stays with the words it had.
  const [outcome, setOutcome] = useState('');
  const chosen = (change: MySettingChange) => {
    setOutcome('');
    display.chosen(change);
  };
  return (
    <div className={styles.preferences} role="group" aria-label="Display" ref={group} tabIndex={-1}>
      <span className={styles.themeIcon}>{themeIcons[theme]}</span>
      <SelectField
        label="Theme"
        className={styles.preference}
        options={[
          { id: 'system', label: 'System' },
          { id: 'light', label: 'Light' },
          { id: 'dark', label: 'Dark' },
        ]}
        selectedKey={theme}
        onSelectionChange={(k) => {
          setTheme(k as ThemeChoice);
          chosen({ key: myThemeKey, value: k as ThemeChoice });
        }}
      />
      <SelectField
        label="Density"
        className={styles.preference}
        options={[
          { id: 'auto', label: 'Automatic' },
          { id: 'standard', label: 'Standard' },
          { id: 'comfortable', label: 'Touch' },
          { id: 'compact', label: 'Compact' },
        ]}
        selectedKey={density}
        onSelectionChange={(k) => {
          setDensity(k as DensityChoice);
          chosen({ key: myDensityKey, value: k as DensityChoice });
        }}
      />
      <div className={styles.keep}>
        {canSave ? (
          <CheckboxField
            className={styles.only}
            label="Only on this device"
            help="Theme and density changes are kept as your default, used on any device where you have not chosen. Tick this to keep a change on this device alone. A choice made on a device always comes first there."
            isSelected={onlyHere}
            onChange={setOnlyHere}
          />
        ) : (
          <p className={styles.note}>This demo account is shared, so a change here stays on this device.</p>
        )}
        {canSave && unsaved && (
          <div ref={warning}>
            <StatusMessage
              kind="warning"
              title="Not saved as your default"
              actions={
                <Button
                  isPending={isSaving}
                  onPress={() => {
                    setOutcome('');
                    saveAgain({
                      onSuccess: () => {
                        setOutcome('Saved as your default.');
                        // The button goes with the message, and the keyboard would start at the top of the page again.
                        if (warning.current?.contains(document.activeElement)) group.current?.focus();
                      },
                      onError: () => setOutcome('Still not saved as your default.'),
                    });
                  }}
                >
                  Try again
                </Button>
              }
            >
              {whyUnsaved(unsaved.error)}
            </StatusMessage>
          </div>
        )}
        <p role="status" className="sr-only">
          {outcome}
        </p>
      </div>
    </div>
  );
}
