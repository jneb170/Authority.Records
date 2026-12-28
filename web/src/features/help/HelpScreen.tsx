// Help's first page (roadmap 1.6, control SA-5): what do you want to do? It lists the tasks of guides.ts by topic, each a
// link to its own page (HelpTaskScreen.tsx), so the page is a screen of titles and not sixteen of text. First the tasks
// of the screen the person came from, then the tasks that are their work, and the rest behind one line. A search box
// finds a task by any word in it. Anybody signed in may open it, and it asks the server for nothing of its own.
import { useEffect, useId, useState } from 'react';
import { Link } from '@tanstack/react-router';
import { TextField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { useHelpAudience } from './audience';
import { helpTasks, topics, type HelpTask } from './guides';
import { searchHelp } from './searchHelp';
import styles from './help.module.css';

/** Said on every Help page: the screens are the authority, and they differ by role and agency. */
export const helpFootnote =
  'Your role and your agency’s settings decide what you see. Where a screen differs from Help, follow the screen and your agency’s policy.';

export function HelpScreen() {
  useEffect(() => {
    document.title = 'Help — Authority Records';
  }, []);
  const [typed, setTyped] = useState('');
  const { isYours, from } = useHelpAudience(helpTasks);
  const yours = helpTasks.filter(isYours);
  const others = helpTasks.filter((task) => !isYours(task));
  const searching = typed.trim() !== '';
  return (
    <div className={styles.page}>
      <PageHeader title="Help" meta="Choose what you want to do. Each answer is a few steps." />
      <TextField
        type="search"
        label="Search help"
        placeholder="A word or two, such as citation or password"
        value={typed}
        onChange={setTyped}
        enterKeyHint="search"
        maxLength={60}
        className={styles.search}
      />
      <Found tasks={searching ? searchHelp(helpTasks, typed) : undefined} />
      {!searching && (
        <>
          {from && (
            <TaskList
              title={`On ${from.entry.label}`}
              note="The screen you came from."
              tasks={from.tasks}
              className={styles.from}
            />
          )}
          <Topics title="Your work" tasks={yours} hideTitle={!from && others.length === 0} />
          {others.length > 0 && (
            <details className={styles.others}>
              <summary>
                Other help{' '}
                <span className={styles.quiet}>
                  ({others.length === 1 ? '1 task that is' : `${others.length} tasks that are`} not part of your work
                  here)
                </span>
              </summary>
              <Topics title="Other help" tasks={others} hideTitle />
            </details>
          )}
        </>
      )}
      <p className={styles.footnote}>{helpFootnote}</p>
    </div>
  );
}

/**
 * What a search found, the nearest first; said aloud as the person types. The line that says it is on the page, empty,
 * before anybody searches: a screen reader says what changes in it, not what it arrives with.
 */
function Found({ tasks }: { tasks: readonly HelpTask[] | undefined }) {
  return (
    <div className={tasks ? styles.found : 'sr-only'}>
      <p role="status" className={styles.quiet}>
        {tasks && countOf(tasks.length)}
      </p>
      {tasks && tasks.length > 0 && (
        <section aria-label="Search results">
          <Links tasks={tasks} />
        </section>
      )}
    </div>
  );
}

const countOf = (found: number) =>
  found === 0
    ? 'Nothing in Help has those words. Try one word, or another word for it.'
    : found === 1
      ? '1 task'
      : `${found} tasks`;

/** The tasks under their topics, each topic a short list; a topic with none of the tasks is left out. */
function Topics({ title, tasks, hideTitle }: { title: string; tasks: readonly HelpTask[]; hideTitle: boolean }) {
  const id = useId();
  return (
    <section aria-labelledby={id} className={styles.group}>
      <h2 id={id} className={hideTitle ? 'sr-only' : styles.groupTitle}>
        {title}
      </h2>
      <div className={styles.topics}>
        {topics.map((topic) => {
          const inTopic = tasks.filter((task) => task.topic === topic.id);
          return inTopic.length === 0 ? null : (
            <TaskList key={topic.id} title={topic.title} tasks={inTopic} level={3} className={styles.topic} />
          );
        })}
      </div>
    </section>
  );
}

function TaskList({
  title,
  note,
  tasks,
  level = 2,
  className,
}: {
  title: string;
  note?: string;
  tasks: readonly HelpTask[];
  level?: 2 | 3;
  className?: string | undefined;
}) {
  const id = useId();
  const Heading = level === 2 ? 'h2' : 'h3';
  return (
    <section aria-labelledby={id} className={className}>
      <Heading id={id} className={styles.topicTitle}>
        {title}
        {note && <span className={styles.titleNote}> {note}</span>}
      </Heading>
      <Links tasks={tasks} />
    </section>
  );
}

export function Links({ tasks, current }: { tasks: readonly HelpTask[]; current?: string }) {
  return (
    <ul className={styles.links}>
      {tasks.map((task) => (
        <li key={task.address}>
          <Link
            className="standaloneLink"
            to="/help/$task"
            params={{ task: task.address }}
            aria-current={task.address === current ? 'page' : undefined}
          >
            {task.title}
          </Link>
        </li>
      ))}
    </ul>
  );
}
