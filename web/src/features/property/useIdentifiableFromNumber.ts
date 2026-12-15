// An item with a serial or an owner-applied number can be told apart (propertyForm: the form refuses No with a number),
// so while "Can it be told apart?" is unanswered, typing one answers it Yes. An answer the user gave, even No, is never
// changed. If the number is taken away again while the answer is still the one given here, the question is unanswered
// again (nobody chose Yes, and Yes puts the item in the jurisdiction's shared index). Nothing is answered on a screen
// that only reads.
import { useEffect, useRef } from 'react';
import { useController, useWatch, type Control } from 'react-hook-form';
import { hasNumber, type PropertyFormValues } from './propertyForm';

export function useIdentifiableFromNumber(control: Control<PropertyFormValues>, isReadOnly: boolean) {
  const serialNumberState = useWatch({ control, name: 'serialNumberState' });
  const serialNumber = useWatch({ control, name: 'serialNumber' });
  const ownerAppliedNumber = useWatch({ control, name: 'ownerAppliedNumber' });
  const { value, onChange } = useController({ control, name: 'isIdentifiable' }).field;
  const numbered = hasNumber({ serialNumberState, serialNumber, ownerAppliedNumber });
  const answeredHere = useRef(false);
  useEffect(() => {
    if (isReadOnly) return;
    if (value === '' && numbered) {
      answeredHere.current = true;
      onChange('yes');
    } else if (answeredHere.current && value === 'yes' && !numbered) {
      answeredHere.current = false;
      onChange('');
    } else if (value !== 'yes') {
      answeredHere.current = false; // the user chose something else, or the form was reset
    }
  }, [isReadOnly, value, numbered, onChange]);
}
