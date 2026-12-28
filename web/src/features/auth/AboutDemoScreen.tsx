// The public "About this demo" page (roadmap 0.1, landing page): what the demo shows, that all of it is fictional, how
// to explore it, how it is built and, where the server names them, who built it. Public like the sign-in page, and shown
// only where the demo sign-in is on (routes/base.tsx, which has read the sign-in options); the page calls no other API.
import { useEffect, useRef } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { signInOptionsQuery } from '../../auth/session';
import styles from './AboutDemoScreen.module.css';

export function AboutDemoScreen() {
  const heading = useRef<HTMLHeadingElement>(null);
  const options = useQuery(signInOptionsQuery).data;
  const builtBy = options?.builtBy;
  const offersRoles = (options?.demoRoles ?? []).length > 0;
  useEffect(() => {
    document.title = 'About this demo — Authority Records';
    heading.current?.focus();
  }, []);

  return (
    <div className={styles.page}>
      <main className={styles.card} id="main-content">
        <p className={styles.brand}>
          <span className={styles.brandMark} aria-hidden="true">
            AR
          </span>
          Authority Records
        </p>
        <h1 ref={heading} tabIndex={-1}>
          About this demo
        </h1>
        <p className={styles.notice} role="note">
          Everything here is fictional. The agency, officers, people, vehicles, photos and reports are made up. Do not
          enter real information.
        </p>

        <h2>What it is</h2>
        <p>
          Authority Records is a records management system for a police agency: the reports, people, vehicles, property,
          arrests and citations an agency keeps, with the review, audit and reporting rules around them.
        </p>

        <h2>What the demo shows</h2>
        <ul>
          <li>Incident reports from draft to supervisor approval, with narratives, people, vehicles and property.</li>
          <li>Arrests and citations linked to incidents, with charges from a code catalog.</li>
          <li>Case management: assignment, screening, tasks and filing with the prosecutor.</li>
          <li>
            The master name, vehicle, property and location indexes, with duplicate checks, and duplicate review and
            merge for names.
          </li>
          <li>Search across records, standard reports and an analytics page.</li>
          <li>One app on a computer, a tablet and a phone, with a menu and actions that follow the role.</li>
          <li>NIBRS segments checked in the report, and warrants and protection orders.</li>
          <li>Roles and permissions checked on the server, record locks, and an audit trail of who viewed what.</li>
        </ul>
        <p>
          <Link className="standaloneLink" to="/features">
            See the features, with pictures
          </Link>
        </p>
        <p className={styles.muted}>
          Not everything planned is built. For example, the app needs a connection to the server, and it does not check
          names or plates with the state and the FBI yet.
        </p>

        <h2>How to explore it</h2>
        <ul>
          <li>
            {offersRoles ? (
              <>
                Choose your role on the first page and press <strong>Explore the live demo</strong>. Each press starts a
                new visitor at a fictional agency. <strong>Switch role</strong>, at the top of every page, shows the
                same agency with another role's menu and actions.
              </>
            ) : (
              <>
                Press <strong>Explore the live demo</strong> on the first page. Each press starts a new visitor at a
                fictional agency.
              </>
            )}
          </li>
          <li>Create or change anything you like. Visitors have an hourly limit on new records.</li>
          <li>
            Other visitors see what you add, and it stays until the demo is next set back to its starting data. That has
            no fixed day.
          </li>
        </ul>
        <a className={styles.primaryLink} href="/account/login">
          Go to the first page
        </a>

        <h2>How it is built</h2>
        <p>
          A .NET application with a React front end, PostgreSQL, and a documented HTTP API, deployed by a pipeline that
          rolls back by itself when a release fails its checks.
        </p>
        {builtBy && (
          <p className={styles.builtBy}>
            {builtBy.authorName && <span>Built by {builtBy.authorName}</span>}
            {builtBy.linkedInUrl && (
              <a className="standaloneLink" href={builtBy.linkedInUrl} target="_blank" rel="noopener">
                LinkedIn
              </a>
            )}
            {builtBy.websiteUrl && (
              <a className="standaloneLink" href={builtBy.websiteUrl} target="_blank" rel="noopener">
                Website
              </a>
            )}
          </p>
        )}
      </main>
    </div>
  );
}
