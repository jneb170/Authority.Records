// What somebody entered is told from the app's own words on every record screen (tokens.css, --value-weight;
// components/Value.tsx). The static rules are read from the files on disk, as layoutRules.test.ts reads its own.
import { readdirSync, readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { render, screen } from '@testing-library/react';
import { Dd, StandIn, isStandIn } from '../components/Value';
import { SelectField, TextField } from '../components/fields';

const src = resolve(import.meta.dirname, '..');
const files = readdirSync(src, { recursive: true, encoding: 'utf8' })
  .map((f) => f.replace(/\\/g, '/'))
  .filter((f) => !f.startsWith('prototypes/'));
const read = (f: string) => readFileSync(join(src, f), 'utf8');
const withoutComments = (css: string) => css.replace(/\/\*[\s\S]*?\*\//g, '');

describe('a fact list', () => {
  const screens = files.filter((f) => f.endsWith('.tsx') && !/\.test\.tsx$/.test(f) && f !== 'components/Value.tsx');

  it('reads some screens', () => {
    expect(screens.length).toBeGreaterThan(200);
  });

  it('writes every value with Dd, so the app’s stand-in words are never shown as an entry', () => {
    expect(screens.filter((f) => /<dd[\s>]/.test(read(f)))).toEqual([]);
  });

  it('lets no class used on a value turn an entry quiet (a plate or VIN in a muted monospace)', () => {
    // The classes a screen gives what it says itself; any other muted class on a value needs its `dd.` override.
    const appsOwn = new Set(['empty', 'muted', 'note', 'undecidedText']);
    const quiet: string[] = [];
    let used = 0;
    for (const f of screens) {
      const text = read(f);
      const sheet = /import styles from '([^']+\.module\.css)'/.exec(text)?.[1];
      if (!sheet) continue;
      const css = withoutComments(read(join(f, '..', sheet)));
      for (const [tag] of text.matchAll(/<Dd\b[^>]*className=\{[^}]*\}/g))
        for (const [, name = ''] of tag.matchAll(/styles\.(\w+)/g)) {
          used += 1;
          const muted = new RegExp(`(^|\\n)\\.${name} \\{[^}]*color: var\\(--color-text-muted\\)`).test(css);
          if (muted && !appsOwn.has(name) && !css.includes(`dd.${name}:not([data-stand-in])`))
            quiet.push(`${f}: ${name}`);
        }
    }
    expect(used).toBeGreaterThan(10);
    expect(quiet).toEqual([]);
  });

  it('gives the value the value look and the label the quiet one, for every screen at once', () => {
    const css = withoutComments(read('theme/global.css'));
    expect(css).toMatch(/\ndd \{[^}]*color: var\(--color-value\);[^}]*font-weight: var\(--value-weight\);/);
    expect(css).toMatch(/\ndt \{[^}]*color: var\(--color-text-muted\);[^}]*font-weight: 400;/);
    expect(css).toMatch(
      /dd\[data-stand-in\],\n\.standIn \{[^}]*color: var\(--color-text-muted\);[^}]*font-weight: 400;/,
    );
  });
});

describe('a field', () => {
  const css = withoutComments(read('components/fields.module.css'));

  it('shows what is typed or chosen in the value look, and its prompts quietly', () => {
    expect(css).toMatch(/\.control \{[^}]*color: var\(--color-value\);[^}]*font-weight: var\(--value-weight\);/);
    expect(css).toMatch(/\.control::placeholder \{[^}]*color: var\(--color-text-muted\);[^}]*font-weight: 400;/);
    expect(css).toMatch(/\.control\[data-stand-in\] \{[^}]*color: var\(--color-text-muted\);[^}]*font-weight: 400;/);
    expect(css).toMatch(/\.description \{[^}]*color: var\(--color-text-muted\);/);
  });
});

describe('the app’s stand-in words', () => {
  it('knows its own words and nothing an officer may also choose or type', () => {
    for (const word of [
      '—',
      'Not recorded',
      'Not set',
      'Not answered',
      'Name withheld',
      '[Withheld]',
      ' Not given ',
      'Not shown to you.',
    ])
      expect(isStandIn(word), word).toBe(true);
    for (const word of ['None', 'Unknown', 'No', 'Reyes', '', 'Not recorded by the officer', undefined, 28])
      expect(isStandIn(word), String(word)).toBe(false);
  });

  it('marks a fact whose value is one of them, or that the screen says is the app’s, and no other', () => {
    render(
      <dl>
        <dt>Seen by a magistrate</dt>
        <Dd>Not recorded</Dd>
        <dt>Jail</dt>
        <Dd>Collin County Jail</Dd>
        <dt>Assisting officers</dt>
        <Dd standIn>None</Dd>
        <dt>Scars</dt>
        <Dd className="mono">None</Dd>
        <dt>Victim</dt>
        <Dd>
          Jane Roe <StandIn>pseudonym</StandIn>
        </Dd>
      </dl>,
    );
    expect(screen.getByText('Not recorded')).toHaveAttribute('data-stand-in');
    expect(screen.getByText('Collin County Jail')).not.toHaveAttribute('data-stand-in');
    const none = screen.getAllByText('None');
    expect(none[0]).toHaveAttribute('data-stand-in');
    // Typed or chosen by somebody, for all the screen knows: an entry.
    expect(none[1]).not.toHaveAttribute('data-stand-in');
    expect(none[1]).toHaveClass('mono');
    expect(screen.getByText(/Jane Roe/)).not.toHaveAttribute('data-stand-in');
    expect(screen.getByText('pseudonym')).toHaveClass('standIn');
  });

  it('marks a read-only field that holds one, never a field somebody can type in', () => {
    const { rerender } = render(<TextField label="From a motor vehicle stop?" value="Not answered" isReadOnly />);
    expect(screen.getByRole('textbox')).toHaveAttribute('data-stand-in');
    rerender(<TextField label="From a motor vehicle stop?" value="Yes" isReadOnly />);
    expect(screen.getByRole('textbox')).not.toHaveAttribute('data-stand-in');
    rerender(<TextField label="Description" value="Not answered" onChange={() => {}} />);
    expect(screen.getByRole('textbox')).not.toHaveAttribute('data-stand-in');
  });

  it('shows a select’s option that holds no value quietly, whatever the screen calls it, and a chosen one as a value', () => {
    const options = [
      { id: '', label: 'Any status' },
      { id: 'Closed', label: 'Closed' },
    ];
    const { rerender } = render(<SelectField label="Status" options={options} selectedKey="" />);
    const shown = (text: string) =>
      screen.getByRole('button', { name: /Status/ }).querySelector('.standIn')?.textContent === text;
    expect(shown('Any status')).toBe(true);
    rerender(<SelectField label="Status" options={options} selectedKey="Closed" />);
    expect(screen.getByRole('button', { name: /Status/ })).toHaveTextContent('Closed');
    expect(screen.getByRole('button', { name: /Status/ }).querySelector('.standIn')).toBeNull();
    // An item an agency named as the empty option is, chosen: an entry.
    const scars = [
      { id: '', label: 'None' },
      { id: 'a1', label: 'None' },
    ];
    rerender(<SelectField label="Status" options={scars} selectedKey="a1" />);
    expect(screen.getByRole('button', { name: /Status/ }).querySelector('.standIn')).toBeNull();
    rerender(<SelectField label="Status" options={scars} selectedKey="" />);
    expect(shown('None')).toBe(true);
  });

  it('does the same in the box of a long list', () => {
    const makes = [
      { id: '', label: 'Any' },
      ...Array.from({ length: 300 }, (_, i) => ({ id: `M${i}`, label: `Make ${i}` })),
    ];
    const { rerender } = render(<SelectField label="Make" options={makes} selectedKey="" />);
    expect(screen.getByRole('combobox', { name: /Make/ })).toHaveValue('Any');
    expect(screen.getByRole('combobox', { name: /Make/ })).toHaveAttribute('data-stand-in');
    rerender(<SelectField label="Make" options={makes} selectedKey="M7" />);
    expect(screen.getByRole('combobox', { name: /Make/ })).toHaveValue('Make 7');
    expect(screen.getByRole('combobox', { name: /Make/ })).not.toHaveAttribute('data-stand-in');
  });
});
