// Where report approval (1.1) shows its review state and actions on the incident editor: submit, approve, return,
// and the frozen state while a report waits for review. Empty until the Incidents track fills it; it lives in its own
// folder so that work does not edit the editor's components (Documents/specs/web-incidents.md, "Room for report
// approval").
import type { Incident } from '../api';

export interface ReviewSlotProps {
  incident: Incident;
}

/** Nothing yet: 1.1 renders the report's review state from `incident` here. */
export function ReviewSlot(props: ReviewSlotProps) {
  void props;
  return null;
}
