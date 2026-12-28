// The theme and density choices as the controls list them, in the navigation and on My settings.
import type { DensityChoice, ThemeChoice } from './preferences';

export const themeOptions: { id: ThemeChoice; label: string }[] = [
  { id: 'system', label: 'System' },
  { id: 'light', label: 'Light' },
  { id: 'dark', label: 'Dark' },
];

export const densityOptions: { id: DensityChoice; label: string }[] = [
  { id: 'auto', label: 'Automatic' },
  { id: 'standard', label: 'Standard' },
  { id: 'comfortable', label: 'Touch' },
  { id: 'compact', label: 'Compact' },
];
