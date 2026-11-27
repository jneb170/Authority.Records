import type { ReactNode } from 'react';
import { ApiProblem, ProblemCodes } from '../api/problems';
import { StatusMessage } from './StatusMessage';

/** Plain-language titles for the codes a user meets. Anything else shows the server's own title and detail. */
const titles: Record<string, string> = {
  [ProblemCodes.forbidden]: 'You do not have permission to do that',
  [ProblemCodes.moduleSwitchedOff]: 'Switched off for this agency',
  [ProblemCodes.notFound]: 'Not found',
  [ProblemCodes.concurrency]: 'Someone else changed this record',
  [ProblemCodes.demoLimit]: 'Demo limit reached',
  [ProblemCodes.rateLimited]: 'Too many attempts',
  [ProblemCodes.serverError]: 'Something went wrong',
};

export interface ProblemMessageProps {
  error: unknown;
  /** What was being done, for the title of an unexpected error: "Could not save the incident". */
  action?: string;
  actions?: ReactNode;
  onDismiss?: () => void;
}

/**
 * An API error shown by its `code`, never its status. The server's detail is written for users; a server error
 * adds its trace id so support can find the log entry. Validation errors belong on their fields (see Form), not here.
 */
export function ProblemMessage({ error, action, actions, onDismiss }: ProblemMessageProps) {
  if (!(error instanceof ApiProblem)) {
    return (
      <StatusMessage
        kind="error"
        title={action ?? 'Something went wrong'}
        actions={actions}
        dismissible={!!onDismiss}
        onDismiss={onDismiss}
      >
        The server could not be reached. Check the connection and try again.
      </StatusMessage>
    );
  }
  const { problem } = error;
  const title = (problem.code && titles[problem.code]) ?? action ?? problem.title ?? 'Something went wrong';
  return (
    <StatusMessage kind="error" title={title} actions={actions} dismissible={!!onDismiss} onDismiss={onDismiss}>
      {problem.detail && <p>{problem.detail}</p>}
      {problem.code === ProblemCodes.serverError && problem.traceId && <p>Reference: {problem.traceId}</p>}
    </StatusMessage>
  );
}
