// The Help page (roadmap 1.6, control SA-5): the guides of guides.ts, for anybody signed in. Each task has its own
// address (/app/help#officer-write-a-citation), so it can be linked and the contents can lead to it.
import { Fragment, useEffect } from 'react';
import { PageHeader } from '../../components/PageHeader';
import { guides, type Guide } from './guides';
import styles from './help.module.css';

export function HelpScreen() {
  useEffect(() => {
    document.title = 'Help — Authority Records';
  }, []);
  return (
    <div className={styles.page}>
      <PageHeader title="Help" />
      {guides.map((guide) => (
        <GuideSection key={guide.id} guide={guide} />
      ))}
    </div>
  );
}

function GuideSection({ guide }: { guide: Guide }) {
  const headingId = `${guide.id}-guide`;
  return (
    <article className={styles.guide} aria-labelledby={headingId}>
      <h2 id={headingId}>{guide.title}</h2>
      <p>{guide.intro}</p>
      <nav aria-label={`${guide.title} contents`}>
        <ul className={styles.contents}>
          {guide.tasks.map((task) => (
            <li key={task.id}>
              <a className="standaloneLink" href={`#${guide.id}-${task.id}`}>
                {task.title}
              </a>
            </li>
          ))}
        </ul>
      </nav>
      {guide.tasks.map((task) => {
        const id = `${guide.id}-${task.id}`;
        return (
          <section key={task.id} className={styles.task} aria-labelledby={id}>
            {/* Takes the focus when its link in the contents is followed. */}
            <h3 id={id} tabIndex={-1} className={styles.taskTitle}>
              {task.title}
            </h3>
            {task.intro && <p>{task.intro}</p>}
            <ol className={styles.steps}>
              {task.steps.map((step) => (
                <li key={step}>
                  <Labelled text={step} />
                </li>
              ))}
            </ol>
            {task.notes?.map((note) => (
              <p key={note} className={styles.note}>
                <Labelled text={note} />
              </p>
            ))}
          </section>
        );
      })}
    </article>
  );
}

/** The text with each **screen label** in bold. */
function Labelled({ text }: { text: string }) {
  return (
    <>
      {text
        .split('**')
        .map((part, i) => (i % 2 === 1 ? <strong key={i}>{part}</strong> : <Fragment key={i}>{part}</Fragment>))}
    </>
  );
}
