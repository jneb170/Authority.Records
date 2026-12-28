// Whether a person has every part of a record's form open while they edit (roadmap 4.13, D6): "Open all" in the editing
// bar, for somebody finishing a half-written report. Kept per person on this device (layout/deviceChoice.ts).
import { deviceChoice } from '../layout/deviceChoice';

const choice = deviceChoice('ar.openParts.');

export function useOpenAllChoice(userId: string) {
  const on = choice.useChoice(userId) === 'all';
  return { on, toggle: () => choice.write(userId, on ? '' : 'all') };
}
