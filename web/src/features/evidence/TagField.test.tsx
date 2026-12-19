// The tag fields (D3, D20): a keyboard wedge types a tag and Enter, which reads it and never submits the form around it; a
// location's label is taken where a location is asked for, and said to be one elsewhere.
import { useState } from 'react';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { TagField, TagScanField } from './TagField';

function Bag() {
  const [tag, setTag] = useState('');
  return (
    <form onSubmit={() => submitted()}>
      <TagField label="Tag number" value={tag} onChange={setTag} />
      <output>{tag}</output>
    </form>
  );
}
const submitted = vi.fn();

describe('TagField', () => {
  it('reads the tag on Enter, upper-cased, and never submits the form', async () => {
    const u = userEvent.setup();
    render(<Bag />);
    await u.type(screen.getByRole('textbox', { name: 'Tag number' }), 'e26-00042{Enter}');
    expect(screen.getByRole('textbox', { name: 'Tag number' })).toHaveValue('E26-00042');
    expect(submitted).not.toHaveBeenCalled();
  });

  it('says a location label is not the bag’s tag', async () => {
    const u = userEvent.setup();
    render(<Bag />);
    await u.type(screen.getByRole('textbox', { name: 'Tag number' }), 'LOC:MAIN-GEN{Enter}');
    expect(screen.getByText('LOC:MAIN-GEN is a location label: scan the bag\u2019s tag.')).toBeInTheDocument();
  });
});

describe('TagScanField', () => {
  it('hands on the tags read, keeps what it could not read, and refuses a label where no location is taken', async () => {
    const u = userEvent.setup();
    const onTags = vi.fn();
    render(<TagScanField label="Tags" onTags={onTags} />);
    const box = screen.getByRole('textbox', { name: 'Tags' });
    await u.type(box, 'E26-1001{Enter}');
    expect(onTags).toHaveBeenLastCalledWith(['E26-1001']);
    await u.type(box, 'E2{Enter}');
    expect(box).toHaveValue('E2');
    expect(screen.getByText('E2 is not a tag: 4 to 30 letters, digits and dashes.')).toBeInTheDocument();
    await u.clear(box);
    await u.type(box, 'LOC:MAIN{Enter}');
    expect(screen.getByText('LOC:MAIN is a location label: scan tags here.')).toBeInTheDocument();
  });

  it('takes a location label where the screen asks for one', async () => {
    const u = userEvent.setup();
    const onLocation = vi.fn();
    render(<TagScanField label="Tags" onTags={vi.fn()} onLocation={onLocation} />);
    await u.type(screen.getByRole('textbox', { name: 'Tags' }), 'loc:main-gen{Enter}');
    expect(onLocation).toHaveBeenCalledWith('MAIN-GEN');
  });
});
