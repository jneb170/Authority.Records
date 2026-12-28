// A read that failed, with "Try again". The query forgets its error as soon as it reads again, and the button just pressed
// would go with it: this keeps both until the answer is there, then moves the focus to what was read. Give it a `key` of what
// is read, so the failure of one is never said of the next.
import { useRef, useState } from 'react';
import type { UseQueryResult } from '@tanstack/react-query';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { ProblemMessage } from '../../components/ProblemMessage';

export function ReadProblem({
  query: { error, isFetching, refetch },
  action,
  focusAfter,
}: {
  query: Pick<UseQueryResult, 'error' | 'isFetching' | 'refetch'>;
  action: string;
  /** What to move the focus to once it is read, unless the person has gone on to something else. */
  focusAfter: () => HTMLElement | null;
}) {
  const box = useRef<HTMLDivElement>(null);
  const [last, setLast] = useState(error);
  if (error && error !== last) setLast(error);
  if (!error && !isFetching && last) setLast(null);
  const shown = error ?? (isFetching ? last : null);
  if (!shown) return null;
  const again = async () => {
    const { isSuccess } = await refetch();
    const at = document.activeElement;
    if (isSuccess && (at === document.body || box.current?.contains(at))) focusWhenPresent(focusAfter);
  };
  return (
    <div ref={box}>
      <ProblemMessage
        error={shown}
        action={action}
        actions={
          // Asking again changes no permission.
          isProblem(shown, ProblemCodes.forbidden) ? undefined : (
            <Button isPending={isFetching} onPress={() => void again()}>
              Try again
            </Button>
          )
        }
      />
    </div>
  );
}
