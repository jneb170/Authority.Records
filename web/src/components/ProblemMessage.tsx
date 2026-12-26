import type { ReactNode } from 'react';
import { ApiProblem, ProblemCodes } from '../api/problems';
import { StatusMessage } from './StatusMessage';

/** Plain-language titles for the codes a user meets. Anything else shows the server's own title and detail. */
const titles: Record<string, string> = {
  [ProblemCodes.forbidden]: 'You do not have permission to do that',
  [ProblemCodes.moduleSwitchedOff]: 'Switched off for this agency',
  [ProblemCodes.notFound]: 'Not found',
  // Not "someone else": the same user may have saved it in another tab, and a read taken a moment before the record's
  // copy caught up with its last save is refused the same way.
  [ProblemCodes.concurrency]: 'Someone saved this record meanwhile',
  [ProblemCodes.demoLimit]: 'Demo limit reached',
  [ProblemCodes.rateLimited]: 'Too many attempts',
  [ProblemCodes.serverError]: 'Something went wrong',
  // Roadmap 1.14, A6: each says the search did not complete; the server's detail says why and what to do.
  [ProblemCodes.searchTimeout]: 'The search did not complete',
  [ProblemCodes.searchRebuilding]: 'The search did not complete',
  [ProblemCodes.searchBusy]: 'The search did not complete',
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
  // The person's own choice, not a failure (roadmap 1.5 PR 7b): said quietly, so nobody takes the change for made.
  if (problem.code === ProblemCodes.reauthenticationCancelled)
    return (
      <StatusMessage
        kind="info"
        title={problem.title}
        actions={actions}
        dismissible={!!onDismiss}
        onDismiss={onDismiss}
      >
        <p>{problem.detail}</p>
      </StatusMessage>
    );
  const title = (problem.code && titles[problem.code]) ?? action ?? problem.title ?? 'Something went wrong';
  return (
    <StatusMessage kind="error" title={title} actions={actions} dismissible={!!onDismiss} onDismiss={onDismiss}>
      {problem.detail && <p>{problem.detail}</p>}
      {problem.code === ProblemCodes.serverError && problem.traceId && <p>Reference: {problem.traceId}</p>}
    </StatusMessage>
  );
}
