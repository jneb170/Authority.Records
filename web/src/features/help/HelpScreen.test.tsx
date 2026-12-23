import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { render, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { guides } from './guides';
import { HelpScreen } from './HelpScreen';

describe('HelpScreen', () => {
  it('shows each guide in the list, with a contents link to every task', () => {
    render(<HelpScreen />);
    expect(screen.getByRole('heading', { level: 1, name: 'Help' })).toBeInTheDocument();
    expect(screen.getAllByRole('heading', { level: 2 }).map((h) => h.textContent)).toEqual(guides.map((g) => g.title));
    for (const guide of guides) {
      const contents = screen.getByRole('navigation', { name: `${guide.title} contents` });
      for (const task of guide.tasks) {
        const id = `${guide.id}-${task.id}`;
        expect(within(contents).getByRole('link', { name: task.title })).toHaveAttribute('href', `#${id}`);
        expect(screen.getByRole('heading', { level: 3, name: task.title })).toHaveAttribute('id', id);
      }
    }
  });

  it('shows screen labels in bold, without the marks', () => {
    const { container } = render(<HelpScreen />);
    expect(screen.getAllByText('New incident', { selector: 'strong' }).length).toBeGreaterThan(0);
    expect(container.textContent).not.toContain('**');
  });

  it('keeps each task address unique and each pair of marks closed', () => {
    for (const guide of guides) {
      expect(new Set(guide.tasks.map((t) => t.id)).size).toBe(guide.tasks.length);
      for (const task of guide.tasks)
        for (const text of [...task.steps, ...(task.notes ?? [])]) expect(text.split('**').length % 2).toBe(1);
    }
  });

  // A renamed button would leave a guide naming one that is not there: each label must still be written in a screen.
  it('names only labels that some screen still writes', () => {
    const sources = (folder: string): string[] =>
      readdirSync(folder, { withFileTypes: true }).flatMap((entry) => {
        const path = join(folder, entry.name);
        if (entry.isDirectory()) return entry.name === 'help' ? [] : sources(path);
        return /(?<!\.test)\.tsx?$|\.razor$/.test(entry.name) ? [readFileSync(path, 'utf8')] : [];
      });
    // Some administration screens are still the classic pages of the UI host.
    const classic = join(process.cwd(), '..', 'Modules.Records.UI');
    const screens = [join(process.cwd(), 'src'), join(classic, 'Pages'), join(classic, 'Components')]
      .flatMap(sources)
      .join('\n');
    const labels = guides
      .flatMap((g) => g.tasks.flatMap((task) => [...task.steps, ...(task.notes ?? [])]))
      .flatMap((text) => text.split('**').filter((_, i) => i % 2 === 1));
    expect([...new Set(labels)].filter((label) => !screens.includes(label))).toEqual([]);
  });
});
