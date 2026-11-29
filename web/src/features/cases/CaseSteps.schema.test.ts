// The step form's own checks, without the screen.
import { stepSchema, type StepSpec } from './CaseSteps';
import { blankValues } from './CaseSteps';

const spec: StepSpec = {
  label: 'Change',
  help: '',
  submit: 'Save',
  fields: ['investigator', 'due'],
  required: { investigator: 'Choose who is to do the task.', due: 'Choose the due date.' },
};
const ctx = { zone: 'America/Chicago', modes: { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' } as const };
const check = (due: string, keepDue?: string) =>
  stepSchema(spec, ctx, '2026-11-27', keepDue).safeParse({ ...blankValues(), investigator: 'u1', due });

describe("a task's due date", () => {
  it('may stay as it was even when it has passed, so an overdue task can be handed on', () => {
    expect(check('2026-11-20', '2026-11-20').success).toBe(true);
  });

  it('cannot move into the past or more than a year ahead (CaseTask.EnsureDueOn)', () => {
    expect(check('2026-11-26', '2026-11-20').success).toBe(false);
    expect(check('2027-11-29').success).toBe(false);
    expect(check('2027-11-28').success).toBe(true);
  });
});
