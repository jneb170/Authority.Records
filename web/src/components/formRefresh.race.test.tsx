// A keystroke that lands right after a refresh, before the form renders again, is kept: the refresh never unregisters
// the form's fields (a reset without keepDirtyValues or keepFieldsRef empties react-hook-form's field registry until
// the next render, and an input event meanwhile is dropped). The typer is a later sibling, so its effect runs after the
// form's refresh effect and before the re-render the refresh schedules.
import { fireEvent, render, screen } from '@testing-library/react';
import { useEffect } from 'react';
import { useController, useForm, type Control } from 'react-hook-form';
import { useRefreshFromRead } from './formRefresh';

interface Values {
  description: string;
}

function Field({ control }: { control: Control<Values> }) {
  const { field } = useController({ name: 'description', control });
  return <input aria-label="Description" {...field} />;
}

let dirty: boolean[] = [];
function RecordForm({ defaults }: { defaults: Values }) {
  const form = useForm<Values>({ defaultValues: defaults });
  useRefreshFromRead(form, defaults);
  dirty.push(form.formState.isDirty);
  return <Field control={form.control} />;
}

function Typer({ text }: { text: string | undefined }) {
  useEffect(() => {
    if (text !== undefined)
      fireEvent.change(screen.getByRole('textbox', { name: 'Description' }), { target: { value: text } });
  }, [text]);
  return null;
}

it('keeps a keystroke that lands between a refresh and the next render', () => {
  dirty = [];
  const loaded = { description: 'As loaded' };
  const { rerender } = render(
    <>
      <RecordForm defaults={loaded} />
      <Typer text={undefined} />
    </>,
  );
  // The lock's read lands: the same values in a new object (only the lock changed). The user types at once.
  rerender(
    <>
      <RecordForm defaults={{ description: 'As loaded' }} />
      <Typer text="Typed at once" />
    </>,
  );
  expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('Typed at once');
  expect(dirty.at(-1)).toBe(true);
});
