// An item with a serial or an owner-applied number can be told apart (propertyForm: the form refuses No with a number),
// so while "Can it be told apart?" is unanswered, typing one answers it Yes. An answer the user gave, even No, is never
// changed. Nothing is answered on a screen that only reads.
import { useEffect } from 'react';
import { useController, useWatch, type Control } from 'react-hook-form';
import { hasNumber, type PropertyFormValues } from './propertyForm';

export function useIdentifiableFromNumber(control: Control<PropertyFormValues>, isReadOnly: boolean) {
  const serialNumberState = useWatch({ control, name: 'serialNumberState' });
  const serialNumber = useWatch({ control, name: 'serialNumber' });
  const ownerAppliedNumber = useWatch({ control, name: 'ownerAppliedNumber' });
  const { value, onChange } = useController({ control, name: 'isIdentifiable' }).field;
  const numbered = hasNumber({ serialNumberState, serialNumber, ownerAppliedNumber });
  useEffect(() => {
    if (!isReadOnly && value === '' && numbered) onChange('yes');
  }, [isReadOnly, value, numbered, onChange]);
}
