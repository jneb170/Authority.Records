import { act, renderHook } from '@testing-library/react';
import { useForm } from 'react-hook-form';
import { SerialStates } from './api';
import { emptyValues, type PropertyFormValues } from './propertyForm';
import { useIdentifiableFromNumber } from './useIdentifiableFromNumber';

function setup(start: Partial<PropertyFormValues> = {}, isReadOnly = false) {
  return renderHook(() => {
    const form = useForm<PropertyFormValues>({ defaultValues: { ...emptyValues(), ...start } });
    useIdentifiableFromNumber(form.control, isReadOnly);
    return form;
  });
}

describe('the answer to "Can it be told apart?"', () => {
  it('becomes Yes when a serial number is typed while it is unanswered', () => {
    const { result } = setup();
    expect(result.current.getValues('isIdentifiable')).toBe('');
    act(() => result.current.setValue('serialNumber', 'SN-1'));
    expect(result.current.getValues('isIdentifiable')).toBe('yes');
  });

  it('becomes Yes for an owner-applied number too', () => {
    const { result } = setup();
    act(() => result.current.setValue('ownerAppliedNumber', 'OAN 7'));
    expect(result.current.getValues('isIdentifiable')).toBe('yes');
  });

  it('is not answered by a serial that does not count (none, unknown, or blank)', () => {
    const { result } = setup({ serialNumberState: SerialStates.none, serialNumber: 'SN-1' });
    expect(result.current.getValues('isIdentifiable')).toBe('');
    act(() => result.current.setValue('serialNumber', '  '));
    expect(result.current.getValues('isIdentifiable')).toBe('');
  });

  it('never changes an answer the user gave', () => {
    const { result } = setup({ isIdentifiable: 'no' });
    act(() => result.current.setValue('serialNumber', 'SN-1'));
    expect(result.current.getValues('isIdentifiable')).toBe('no');
  });

  it('goes back to unanswered when the number it answered for is taken away', () => {
    const { result } = setup();
    act(() => result.current.setValue('serialNumber', 'SN-1'));
    expect(result.current.getValues('isIdentifiable')).toBe('yes');
    act(() => result.current.setValue('serialNumber', ''));
    expect(result.current.getValues('isIdentifiable')).toBe('');
  });

  it('keeps a Yes the user chose when the number is taken away', () => {
    const { result } = setup({ isIdentifiable: 'yes', serialNumber: 'SN-1' });
    act(() => result.current.setValue('serialNumber', ''));
    expect(result.current.getValues('isIdentifiable')).toBe('yes');
  });

  it('answers nothing on a screen that only reads', () => {
    const { result } = setup({ serialNumber: 'SN-1' }, true);
    expect(result.current.getValues('isIdentifiable')).toBe('');
  });
});
