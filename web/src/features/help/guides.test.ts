import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';
import { navigation } from '../../layout/navigation';
import { guides, helpTasks, markedTexts, taskAt, topics } from './guides';

describe('the Help guides', () => {
  it('give each task an address of its own, under a topic that has a place on the first page', () => {
    expect(new Set(helpTasks.map((task) => task.address)).size).toBe(helpTasks.length);
    expect(taskAt('officer-write-a-citation')?.title).toBe('Write a citation');
    const listed: readonly string[] = topics.map((topic) => topic.id);
    expect(helpTasks.filter((task) => !listed.includes(task.topic))).toEqual([]);
    for (const topic of topics) expect(helpTasks.some((task) => task.topic === topic.id)).toBe(true);
  });

  it('close each pair of marks, and mark nothing in an intro, which is shown as written', () => {
    for (const task of helpTasks) {
      for (const text of markedTexts(task)) expect(text.split('**').length % 2).toBe(1);
      expect(task.intro ?? '').not.toContain('**');
    }
    for (const guide of guides) expect((guide.note ?? '').split('**').length % 2).toBe(1);
  });

  // Whose work a task is follows its menu entry (audience.ts): a renamed entry would make the task nobody's.
  it('start each task from an entry the menu has', () => {
    const labels = navigation.flatMap((section) => section.entries.map((entry) => entry.label));
    expect(helpTasks.filter((task) => task.menu !== undefined && !labels.includes(task.menu))).toEqual([]);
  });

  // A renamed button would leave a guide naming one that is not there: each label must still be written in a screen.
  it('name only labels that some screen still writes', () => {
    const sources = (folder: string): string[] =>
      readdirSync(folder, { withFileTypes: true }).flatMap((entry) => {
        const path = join(folder, entry.name);
        if (entry.isDirectory()) return entry.name === 'help' ? [] : sources(path);
        return /(?<!\.test)\.tsx?$/.test(entry.name) ? [readFileSync(path, 'utf8')] : [];
      });
    const screens = sources(join(process.cwd(), 'src')).join('\n');
    const labels = [...helpTasks.flatMap(markedTexts), ...guides.map((guide) => guide.note ?? '')].flatMap((text) =>
      text.split('**').filter((_, i) => i % 2 === 1),
    );
    expect([...new Set(labels)].filter((label) => !screens.includes(label))).toEqual([]);
  });
});
