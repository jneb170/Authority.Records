// The public "About this demo" page (roadmap 0.1, landing page): what the demo shows, that all of it is fictional, how
// to explore it, and where to read how it is built. Public like the sign-in page, and shown only where the demo
// sign-in is on (routes/base.tsx); the page itself calls no API.
import { useEffect, useRef } from 'react';
import { Link } from '@tanstack/react-router';
import styles from './AboutDemoScreen.module.css';

const repo = 'https://github.com/jneb170/Authority.Records';

export function AboutDemoScreen() {
  const heading = useRef<HTMLHeadingElement>(null);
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
          Authority Records is a records management system for a police agency: the reports, people, vehicles,
          property, arrests and citations an agency keeps, with the review, audit and reporting rules around them.
        </p>

        <h2>What the demo shows</h2>
        <ul>
          <li>Incident reports from draft to supervisor approval, with narratives, people, vehicles and property.</li>
          <li>Arrests and citations linked to incidents, with charges from a code catalog.</li>
          <li>Case management: assignment, screening, tasks and filing with the prosecutor.</li>
          <li>The master name, vehicle, property and location indexes, with duplicate checks, and duplicate review and merge for names.</li>
          <li>Search across records, standard reports and an analytics page.</li>
          <li>NIBRS segments checked in the report, and warrants and protection orders.</li>
          <li>Roles and permissions checked on the server, record locks, and an audit trail of who viewed what.</li>
        </ul>
        <p className={styles.muted}>
          Not everything on the roadmap is built. For example, only juvenile records are withheld by rule today; the
          sensitive and internal restriction kinds are planned.
        </p>

        <h2>How to explore it</h2>
        <ul>
          <li>
            Press <strong>Explore the live demo</strong> on the sign-in page. Each press starts a visitor who is a
            supervisor at a fictional agency, so you can approve reports and open the supervisor's screens.
          </li>
          <li>Create or change anything you like. Visitors have an hourly limit on new records.</li>
          <li>The demo is reset to its starting data each night, so what you add will not last.</li>
        </ul>
        <Link className={styles.primaryLink} to="/sign-in">
          Go to sign-in
        </Link>

        <h2>How it is built</h2>
        <p>
          A .NET application with a React front end, PostgreSQL, and a documented HTTP API, deployed by a pipeline that
          rolls back by itself when a release fails its checks. The code, the design and the plan are public:
        </p>
        <ul>
          <li>
            <a className="standaloneLink" href={`${repo}/blob/master/ARCHITECTURE.md`}>Architecture</a>
          </li>
          <li>
            <a className="standaloneLink" href={`${repo}/blob/master/Documents/rms-feature-roadmap.md`}>Roadmap</a>
          </li>
          <li>
            <a className="standaloneLink" href={`${repo}/tree/master/deploy/aws`}>Deployment code</a>
          </li>
          <li>
            <a className="standaloneLink" href={repo}>Source code</a>
          </li>
        </ul>
      </main>
    </div>
  );
}
