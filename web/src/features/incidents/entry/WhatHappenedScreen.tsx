// "What happened?" (roadmap 4.13, entry by type, E7): the first screen of a new report. The agency's types that are on, in
// its order and its two groups; the first nine take the keys 1 to 9, typing narrows the list and Enter starts the first one
// left. A type is never a wall: the blank report and the call list are always below, and with every type off New opens the
// blank report directly (E2). A call the report is started from is carried into whichever is chosen.
import { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link, Navigate, useNavigate } from '@tanstack/react-router';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { TextField, type TextFieldProps } from '../../../components/fields';
import { PageHeader } from '../../../components/PageHeader';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { claimFocus } from '../../../layout/focusHeading';
import { callQuery } from '../../calls/api';
import styles from '../incidents.module.css';
import { entryChoicesQuery, type EntryChoice } from './api';
import { listTypes, typeForKey } from './chooser';
import { entryPattern } from './patterns';
import own from './entry.module.css';

const narrowId = 'what-happened-narrow';

export function WhatHappenedScreen({ callId }: { callId?: string | undefined }) {
  const user = useCurrentUser();
  const navigate = useNavigate();
  const mayStart = hasPermission(user, Permissions.incidentWrite);
  const choices = useQuery({ ...entryChoicesQuery, enabled: mayStart });
  // The call is read for its number only: the page it is carried to reads it again and decides what to show of it.
  const call = useQuery({ ...callQuery(callId ?? ''), enabled: callId !== undefined && mayStart });
  const [typed, setTyped] = useState('');
  useEffect(() => {
    document.title = 'What happened? — Authority Records';
  }, []);
  // The box takes the focus once the list is there, so a number or a word can be typed at once: claimed, or the heading
  // takes it back when the page is reached from inside the app.
  const loaded = choices.data !== undefined;
  useEffect(() => {
    if (loaded) claimFocus(document.getElementById(narrowId));
  }, [loaded]);

  const search = callId ? { call: callId } : {};
  // A type opens its entry page; one whose pattern has no page yet opens the blank report. The call is carried either way.
  const start = (type: EntryChoice) =>
    void (entryPattern(type.pattern)
      ? navigate({ to: '/incidents/start/$typeId', params: { typeId: type.id }, search })
      : navigate({ to: '/incidents/new', search }));

  if (!mayStart)
    return (
      <>
        <PageHeader title="What happened?" />
        <StatusMessage kind="info">
          You can read incident reports but not start one.{' '}
          <Link to="/incidents" search={{}}>
            Back to the incidents
          </Link>
        </StatusMessage>
      </>
    );
  if (choices.error && !choices.data)
    return (
      <>
        <PageHeader eyebrow="New incident" title="What happened?" />
        <ProblemMessage error={choices.error} action="Could not load your agency's list of reports" />
        <Link className="standaloneLink" to="/incidents/new" search={search}>
          Start with a blank report
        </Link>
      </>
    );
  if (!choices.data) return <p aria-busy="true">Loading…</p>;

  const types = choices.data.types;
  // With every type off, New opens the blank report directly, as before there was a list (E2).
  if (types.length === 0) return <Navigate to="/incidents/new" search={search} replace />;

  const listed = listTypes(types, typed);
  const first = listed[0]?.types[0]?.type;

  const onKeyDown: TextFieldProps['onKeyDown'] = (e) => {
    const chosen =
      e.altKey || e.ctrlKey || e.metaKey
        ? undefined
        : (typeForKey(types, e.key, typed) ?? (e.key === 'Enter' ? first : undefined));
    // Any other key goes on to the page: the box has the focus on arrival, and Ctrl+K has to work from it.
    if (!chosen) return e.continuePropagation();
    e.preventDefault();
    start(chosen);
  };

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/incidents" search={{}}>
              Incidents
            </Link>
          </li>
          <li aria-current="page">New incident</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow="New incident"
        title="What happened?"
        meta={
          <span>
            {call.data && `From call ${call.data.callNumber}. `}Press a number, or type to narrow the list and press
            Enter.
          </span>
        }
      />
      <div className={own.narrow}>
        <TextField
          id={narrowId}
          label="Find a kind of report"
          value={typed}
          onChange={setTyped}
          onKeyDown={onKeyDown}
          autoComplete="off"
          enterKeyHint="go"
        />
      </div>
      <p role="status" className="sr-only">
        {typed.trim() === ''
          ? ''
          : first
            ? `${listed.reduce((n, g) => n + g.types.length, 0)} left. Enter starts ${first.name}.`
            : 'Nothing on the list fits. The blank report is below.'}
      </p>
      {listed.map((group) => (
        <section key={group.id} className={own.group} aria-labelledby={`what-happened-${group.id}`}>
          <h2 id={`what-happened-${group.id}`} className={own.groupTitle}>
            {group.label}
          </h2>
          <ul className={own.types}>
            {group.types.map(({ type, key }) => (
              <li key={type.id}>
                <Link
                  className={own.type}
                  {...(entryPattern(type.pattern)
                    ? { to: '/incidents/start/$typeId', params: { typeId: type.id } }
                    : { to: '/incidents/new' })}
                  search={search}
                  data-first={typed.trim() !== '' && type.id === first?.id}
                >
                  {key ? <kbd aria-hidden="true">{key}</kbd> : <span aria-hidden="true" />}
                  <span className={own.typeName}>{type.name}</span>
                  {type.hint && <span className={own.typeHint}>{type.hint}</span>}
                </Link>
              </li>
            ))}
          </ul>
        </section>
      ))}
      {listed.length === 0 && <StatusMessage kind="info">Nothing on the list fits “{typed.trim()}”.</StatusMessage>}
      <ul className={own.others}>
        <li>
          <Link className="standaloneLink" to="/incidents/new" search={search}>
            Start with a blank report
          </Link>
        </li>
        {!callId && hasPermission(user, Permissions.callRead) && (
          <li>
            <Link className="standaloneLink" to="/calls" search={{}}>
              Start from a call
            </Link>
          </li>
        )}
      </ul>
    </>
  );
}
