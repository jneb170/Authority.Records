// One Help task on its own page (/app/help/officer-write-a-citation): its steps, a way straight to the screen it starts
// from, what else to know, a picture where one helps, and the other tasks of its topic beside it. The text is the
// guides' (guides.ts).
import { Fragment, useEffect } from 'react';
import { Link } from '@tanstack/react-router';
import { ArrowRight } from 'lucide-react';
import { PageHeader } from '../../components/PageHeader';
import type { NavEntry } from '../../layout/navigation';
import { useHelpAudience } from './audience';
import { helpTasks, taskAt, topicTitle, type HelpTask } from './guides';
import { helpFootnote, Links } from './HelpScreen';
import type { HelpPicture } from './pictures';
import styles from './help.module.css';

export function HelpTaskScreen({ address }: { address: string }) {
  const task = taskAt(address);
  useEffect(() => {
    document.title = `${task ? task.title : 'Help'} — Authority Records`;
  }, [task]);
  return (
    <div className={styles.page}>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/help">Help</Link>
          </li>
          <li aria-current="page">{task ? task.title : 'Not found'}</li>
        </ol>
      </nav>
      {task ? (
        <Task task={task} />
      ) : (
        <>
          <PageHeader title="No such Help page" />
          <p>The task may have been renamed. Look for it from Help’s first page.</p>
        </>
      )}
    </div>
  );
}

function Task({ task }: { task: HelpTask }) {
  const { isYours, entryFor } = useHelpAudience(helpTasks);
  const topic = topicTitle(task.topic);
  const entry = entryFor(task);
  const inTopic = helpTasks.filter((other) => other.topic === task.topic);
  // Somebody reading about work that is not theirs sees all of the topic; anybody else only what they do.
  const beside = isYours(task) ? inTopic.filter(isYours) : inTopic;
  return (
    <>
      <PageHeader eyebrow={topic} title={task.title} />
      <div className={styles.taskLayout}>
        <article className={styles.task}>
          {task.intro && <p className={styles.intro}>{task.intro}</p>}
          <ol className={styles.steps}>
            {task.steps.map((step) => (
              <li key={step}>
                <Labelled text={step} />
              </li>
            ))}
          </ol>
          {entry && <OpenScreen entry={entry} />}
          {task.notes && (
            <section aria-labelledby="help-notes" className={styles.notes}>
              <h2 id="help-notes">Good to know</h2>
              <ul>
                {task.notes.map((note) => (
                  <li key={note}>
                    <Labelled text={note} />
                  </li>
                ))}
              </ul>
            </section>
          )}
          {task.picture && <Picture picture={task.picture} />}
          {task.guideNote && (
            <p className={styles.footnote}>
              <Labelled text={task.guideNote} />
            </p>
          )}
          <p className={styles.footnote}>{helpFootnote}</p>
        </article>
        {beside.length > 1 && (
          <nav aria-labelledby="help-beside" className={styles.beside}>
            <h2 id="help-beside">{topic}</h2>
            <Links tasks={beside} current={task.address} />
          </nav>
        )}
      </div>
    </>
  );
}

/** The way to the screen the task starts from: a screen of this app, or a page the host still serves (`href`). */
function OpenScreen({ entry }: { entry: NavEntry }) {
  const content = (
    <>
      Open {entry.label}
      <ArrowRight aria-hidden="true" />
    </>
  );
  return (
    <p className={styles.open}>
      {entry.to !== undefined ? (
        <Link className={styles.openLink} to={entry.to}>
          {content}
        </Link>
      ) : (
        <a className={styles.openLink} href={entry.href}>
          {content}
        </a>
      )}
    </p>
  );
}

/** The picture in the theme the page is in: the other file is never asked for. It opens at full size in a new tab. */
function Picture({ picture }: { picture: HelpPicture }) {
  return (
    <figure className={styles.picture}>
      {(['light', 'dark'] as const).map((theme) => (
        <a key={theme} href={picture[theme]} target="_blank" rel="noopener" data-for-theme={theme}>
          <img src={picture[theme]} width={picture.width} height={picture.height} alt={picture.alt} loading="lazy" />
          <span className="sr-only"> Opens at full size in a new tab.</span>
        </a>
      ))}
      <figcaption>{picture.caption}</figcaption>
    </figure>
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
