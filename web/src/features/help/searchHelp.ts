// Finding a Help task by what somebody types: every word typed must be in the task, and a task whose title holds the
// words comes before one that only says them in its steps. Nothing is sent anywhere.
import { markedTexts, type HelpTask } from './guides';

const plain = (text: string) => text.toLowerCase().replaceAll('**', '').replaceAll('’', "'");

const wordsOf = (text: string) =>
  plain(text)
    .split(/[^a-z0-9']+/)
    .filter((word) => word.length > 0);

export function searchHelp(tasks: readonly HelpTask[], typed: string): HelpTask[] {
  const words = wordsOf(typed);
  if (words.length === 0) return [];
  const found: { task: HelpTask; rank: number; order: number }[] = [];
  tasks.forEach((task, order) => {
    const title = plain(task.title);
    const named = `${title} ${plain(task.words ?? '')}`;
    const all = `${named} ${plain(task.intro ?? '')} ${plain(markedTexts(task).join(' '))}`;
    if (!words.every((word) => all.includes(word))) return;
    const rank = words.every((word) => title.includes(word)) ? 0 : words.every((word) => named.includes(word)) ? 1 : 2;
    found.push({ task, rank, order });
  });
  return found.sort((a, b) => a.rank - b.rank || a.order - b.order).map((f) => f.task);
}
