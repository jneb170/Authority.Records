// A newer read landing while the user edits keeps the edit, keeps the form dirty in every render (the leave guard),
// and keeps the version the edit began from, so the save is refused if someone saved meanwhile.
import { act, renderHook } from '@testing-library/react';
import { useForm } from 'react-hook-form';
import { useEditBaseVersion, useRefreshFromRead } from './formRefresh';

interface Values {
  description: string;
  cfsNum: string;
}

function useRecordForm({ defaults, version }: { defaults: Values; version: string }, seen: boolean[]) {
  const form = useForm<Values>({ defaultValues: defaults });
  useRefreshFromRead(form, defaults);
  const pending = form.formState.isDirty;
  seen.push(pending);
  const base = useEditBaseVersion(version, pending);
  return { form, base };
}

it('keeps the edit, the dirty state and the base version when a newer read lands', () => {
  const seen: boolean[] = [];
  const first = { defaults: { description: 'As loaded', cfsNum: '1' }, version: 'v1' };
  const { result, rerender } = renderHook((props) => useRecordForm(props, seen), { initialProps: first });
  act(() => result.current.form.setValue('description', 'Typed, not saved', { shouldDirty: true }));
  expect(result.current.form.formState.isDirty).toBe(true);

  seen.length = 0;
  // Someone saved meanwhile: a newer read with another value and a new version.
  rerender({ defaults: { description: 'Saved elsewhere', cfsNum: '2' }, version: 'v2' });

  expect(result.current.form.getValues()).toEqual({ description: 'Typed, not saved', cfsNum: '2' });
  expect(seen).not.toContain(false);
  expect(result.current.base.current).toBe('v1');
});

it('follows each read while nothing is changed', () => {
  const seen: boolean[] = [];
  const { result, rerender } = renderHook((props) => useRecordForm(props, seen), {
    initialProps: { defaults: { description: 'As loaded', cfsNum: '1' }, version: 'v1' },
  });
  rerender({ defaults: { description: 'Saved elsewhere', cfsNum: '2' }, version: 'v2' });
  expect(result.current.form.getValues().description).toBe('Saved elsewhere');
  expect(result.current.base.current).toBe('v2');
});

it('lets go of the edit when a newer read holds exactly what is on screen', () => {
  // The save went through but its answer was lost, or the same edit was saved in another tab.
  const seen: boolean[] = [];
  const { result, rerender } = renderHook((props) => useRecordForm(props, seen), {
    initialProps: { defaults: { description: 'As loaded', cfsNum: '1' }, version: 'v1' },
  });
  act(() => result.current.form.setValue('description', 'Typed', { shouldDirty: true }));
  rerender({ defaults: { description: 'Typed', cfsNum: '1' }, version: 'v2' });
  expect(result.current.form.formState.isDirty).toBe(false);
  expect(result.current.base.current).toBe('v2');
});

it('is no longer dirty once the user undoes the edit after a newer read', () => {
  const seen: boolean[] = [];
  const { result, rerender } = renderHook((props) => useRecordForm(props, seen), {
    initialProps: { defaults: { description: 'As loaded', cfsNum: '1' }, version: 'v1' },
  });
  act(() => result.current.form.setValue('description', 'Typed', { shouldDirty: true }));
  rerender({ defaults: { description: 'As loaded', cfsNum: '2' }, version: 'v2' });
  act(() => result.current.form.setValue('description', 'As loaded', { shouldDirty: true }));
  expect(result.current.form.formState.isDirty).toBe(false);
});

function usePausableForm({ defaults, paused }: { defaults: Values; paused: boolean }) {
  const form = useForm<Values>({ defaultValues: defaults });
  useRefreshFromRead(form, defaults, { paused });
  void form.formState.errors;
  return form;
}

it('waits while the screen is saving, and refreshes once the save is done', () => {
  const { result, rerender } = renderHook((props) => usePausableForm(props), {
    initialProps: { defaults: { description: 'As loaded', cfsNum: '1' }, paused: false },
  });
  // The save put its answer in the cache: the newer read arrives while the save is still in flight.
  rerender({ defaults: { description: 'As loaded', cfsNum: '2' }, paused: true });
  expect(result.current.getValues().cfsNum).toBe('1');
  rerender({ defaults: { description: 'As loaded', cfsNum: '2' }, paused: false });
  expect(result.current.getValues().cfsNum).toBe('2');
});

it('keeps the errors the user is fixing through a refresh', () => {
  const { result, rerender } = renderHook((props) => usePausableForm(props), {
    initialProps: { defaults: { description: 'As loaded', cfsNum: '1' }, paused: false },
  });
  act(() => result.current.setValue('description', 'Typed', { shouldDirty: true }));
  act(() => result.current.setError('description', { type: 'server', message: 'Too long.' }));
  rerender({ defaults: { description: 'As loaded', cfsNum: '2' }, paused: false });
  expect(result.current.formState.errors.description?.message).toBe('Too long.');
});

it('leaves a refused save submitted when the pause lifts with no newer read', async () => {
  const defaults = { description: 'As loaded', cfsNum: '1' };
  const { result, rerender } = renderHook((props) => usePausableForm(props), {
    initialProps: { defaults, paused: false },
  });
  void result.current.formState.isSubmitted;
  rerender({ defaults, paused: true });
  // The save is refused: the form was submitted, and the server's error is on the field.
  await act(() => result.current.handleSubmit(() => undefined)());
  act(() => result.current.setError('description', { type: 'server', message: 'Too long.' }));
  rerender({ defaults, paused: false });
  // Still submitted: the resolver re-validates as the user fixes the field, and the error goes with the fix.
  expect(result.current.formState.isSubmitted).toBe(true);
  expect(result.current.formState.errors.description?.message).toBe('Too long.');
});
