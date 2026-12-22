// "Was it made on a motor vehicle stop?", on the citation's and the arrest's forms (roadmap 1.17, A5): asked only where the
// agency's state asks for a stop's data, of a user who works with field contacts. Once answered it can be corrected and
// not taken back. The answer decides whether the record is listed as missing its stop data.
import { useController, type Control, type FieldPath, type FieldValues } from 'react-hook-form';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { ChoiceField, yesNo } from '../../components/ChoiceField';
import { TextField } from '../../components/fields';
import { fieldId } from '../../components/form';
import { useStopQuestions } from './StopDataFields';

export const stopQuestionLabel = 'From a motor vehicle stop?';

/** Whether this user is asked: the state's questions, once they are read. */
export function useAsksOfStops(): boolean {
  const user = useCurrentUser();
  return Boolean(useStopQuestions(hasPermission(user, Permissions.fieldContactRead)));
}

export function StopQuestion<T extends FieldValues>({
  formId,
  name,
  control,
  isReadOnly = false,
  className,
}: {
  formId: string;
  name: FieldPath<T>;
  control: Control<T>;
  isReadOnly?: boolean;
  /** Of the question while it can be answered: the whole row of a form's grid. Read only it is a field like the others. */
  className?: string | undefined;
}) {
  const asks = useAsksOfStops();
  const { field, fieldState } = useController({ name, control });
  if (!asks) return null;
  const answer = (field.value as string | undefined) ?? '';
  if (isReadOnly)
    return (
      <TextField
        label={stopQuestionLabel}
        value={yesNo.find((a) => a.id === answer)?.label ?? 'Not answered'}
        isReadOnly
      />
    );
  return (
    <div className={className}>
      <ChoiceField
        id={fieldId(formId, name)}
        label={stopQuestionLabel}
        options={yesNo}
        value={answer}
        onChange={field.onChange}
        error={fieldState.error?.message}
      />
    </div>
  );
}
