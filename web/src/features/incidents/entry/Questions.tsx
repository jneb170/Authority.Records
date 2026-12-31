// Every duplicate question of one refused save, on one screen, in page order (roadmap 4.13, entry by type, E21): each new
// person who may be on file already, two new people of the page who may be one, each new item with a serial number that
// may be on file or twice on the page, and reports that may be of the same event. Nothing was saved. Each is answered
// where it is asked, and one button sends the report again with the answers.
import { useEffect, useRef, useState } from 'react';
import { ExternalLink } from 'lucide-react';
import { Button } from '../../../components/Button';
import { CheckboxField, TextField } from '../../../components/fields';
import { MatchCard, MatchList, notDuplicateReasonMaxLength } from '../../../components/DuplicateReview';
import { StatusBadge } from '../../../components/StatusBadge';
import { formatInstant, utcInstant } from '../../../time/zonedTime';
import { MatchCard as ItemMatchCard, candidateTitle } from '../../property/PropertyMatches';
import { propertyLimits } from '../../property/propertyForm';
import type { PropertyMatchCandidate } from '../../property/api';
import type { PossibleDuplicate } from '../api';
import type { StagedItem } from './fills';
import { MatchCard as VehicleMatchCard, candidateTitle as vehicleCandidateTitle } from '../../vehicles/VehicleMatches';
import type { VehicleMatchCandidate } from '../../vehicles/api';
import { vehicleLimits } from '../../vehicles/vehicleForm';
import { describeVinWarning } from '../../vehicles/vin';
import {
  answerItemNotTheSame,
  answerNotTheSame,
  itemNames,
  takeItemOnFile,
  takeRecordOnFile,
  type StagedPerson,
  type StartQuestions,
} from './startRequest';
import own from './entry.module.css';

export interface QuestionsProps {
  questions: StartQuestions;
  people: readonly StagedPerson[];
  /** The page's items under "What was taken"; a page without that part has none. */
  items?: readonly StagedItem[] | undefined;
  /** The new vehicle of the page as it names it, never by its plate or VIN; left out on a page without one. */
  vehicleName?: string | undefined;
  isSending: boolean;
  zone: string;
  clock: string;
  /** The page's people and items with the answers in them, the reports said to be of another event, and the vehicle's answer. */
  onAnswered: (
    people: StagedPerson[],
    notTheSameReports: string[],
    items: StagedItem[],
    vehicle: VehicleAnswer | undefined,
  ) => void;
  /** Back to the page, to change an entry there. */
  onBack: () => void;
}

type PersonAnswer = { use: { id: string; label: string; recordNumber: number } } | { different: true } | undefined;
/** What was answered about the new vehicle: the one on file, or that it is another, with why its VIN is right where that was asked. */
export type VehicleAnswer =
  | { use: VehicleMatchCandidate }
  | { different: { reviewed: string[]; reason: string | null }; vinReason: string | undefined };
type ItemAnswer = { use: PropertyMatchCandidate } | { different: true } | undefined;

const candidateLabel = (c: { lastOrBusinessName: string; firstName: string | null; middleName: string | null }) =>
  [c.lastOrBusinessName, [c.firstName, c.middleName].filter(Boolean).join(' ')].filter(Boolean).join(', ');

export function Questions({
  questions,
  people,
  items = [],
  vehicleName = 'the vehicle',
  isSending,
  zone,
  clock,
  onAnswered,
  onBack,
}: QuestionsProps) {
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus(), [questions]);
  const [answers, setAnswers] = useState<Record<string, PersonAnswer>>({});
  const [reasons, setReasons] = useState<Record<string, string>>({});
  const [itemAnswers, setItemAnswers] = useState<Record<string, ItemAnswer>>({});
  const [itemReasons, setItemReasons] = useState<Record<string, string>>({});
  const [vehicleUsed, setVehicleUsed] = useState<VehicleMatchCandidate>();
  const [vehicleDifferent, setVehicleDifferent] = useState(false);
  const [vehicleReason, setVehicleReason] = useState('');
  const [vinReason, setVinReason] = useState('');
  const [otherEvents, setOtherEvents] = useState<Record<string, boolean>>({});
  const [missing, setMissing] = useState(false);

  const labelOf = (ref: string) => people.find((p) => p.ref === ref)?.label ?? 'A person';
  const asked = questions.people.filter((q) => people.some((p) => p.ref === q.ref));
  /** Two new entries the agency's setting says have to be one: only the page can settle it, or a record on file for one. */
  const mustBeOne = (q: (typeof asked)[number]) => q.sameAs.some((s) => s.action === 3);
  /** A record on file the agency's setting says is this person. The server calls a question blocked for either reason. */
  const mustUse = (q: (typeof asked)[number]) =>
    q.problem.blocked && (!mustBeOne(q) || q.problem.matches.some((m) => m.action === 3));
  const unanswered = (q: (typeof asked)[number]) => {
    const a = answers[q.ref];
    if (!a) return true;
    if ('use' in a) return false;
    return q.problem.blocked || mustBeOne(q) || (q.problem.reasonRequired && !(reasons[q.ref] ?? '').trim());
  };
  const itemOf = (ref: string) => items.find((i) => i.ref === ref);
  const namesOfItems = itemNames(items);
  const itemName = (ref: string) => namesOfItems.get(ref) ?? 'An item';
  const askedItems = questions.items.filter((q) => itemOf(q.ref) !== undefined);
  /** The item before this one that the record chosen for it stands for already: the two are then saved as one. */
  const joinedTo = (ref: string) => {
    const answer = itemAnswers[ref];
    if (!answer || !('use' in answer)) return undefined;
    const id = answer.use.propertyItemId;
    const before = askedItems.slice(
      0,
      askedItems.findIndex((q) => q.ref === ref),
    );
    const asked = before.find((q) => {
      const a = itemAnswers[q.ref];
      return a && 'use' in a && a.use.propertyItemId === id;
    });
    return items.find((i) => i.ref !== ref && i.propertyItemId === id)?.ref ?? asked?.ref;
  };
  /** Two new items that have to be one entry: only the page can settle it. */
  const itemsMustBeOne = (q: (typeof askedItems)[number]) => q.sameAs.some((s) => s.action === 3);
  const itemUnanswered = (q: (typeof askedItems)[number]) => {
    const a = itemAnswers[q.ref];
    if (!a) return true;
    if ('use' in a) return false;
    return itemsMustBeOne(q) || (q.reasonRequired && !(itemReasons[q.ref] ?? '').trim());
  };
  const { vehicle } = questions;
  const vehicleOpen =
    vehicle !== undefined &&
    vehicleUsed === undefined &&
    ((vehicle.matches.length > 0 && !vehicleDifferent) ||
      vehicle.blocked ||
      (vehicle.reasonRequired && vehicleReason.trim() === '') ||
      (vehicle.vinWarnings.length > 0 && vinReason.trim() === ''));
  const open =
    (vehicleOpen ? 1 : 0) +
    asked.filter(unanswered).length +
    askedItems.filter(itemUnanswered).length +
    questions.reports.filter((r) => !otherEvents[r.incidentId]).length;
  const count = asked.length + askedItems.length + (vehicle ? 1 : 0) + (questions.reports.length > 0 ? 1 : 0);

  const send = () => {
    if (open > 0) {
      setMissing(true);
      return;
    }
    let next = [...people];
    for (const q of asked) {
      const a = answers[q.ref];
      if (a && 'use' in a) next = takeRecordOnFile(next, q.ref, a.use);
      else
        next = answerNotTheSame(next, q, {
          reviewedMatchNameIds: q.problem.matches.map((m) => m.candidate.nameId),
          notDuplicateReason: (reasons[q.ref] ?? '').trim() || null,
        });
    }
    let nextItems = [...items];
    for (const q of askedItems) {
      const a = itemAnswers[q.ref];
      if (a && 'use' in a) nextItems = takeItemOnFile(nextItems, q.ref, a.use);
      else nextItems = answerItemNotTheSame(nextItems, q, (itemReasons[q.ref] ?? '').trim() || null);
    }
    onAnswered(
      next,
      questions.reports.map((r) => r.incidentId),
      nextItems,
      vehicle &&
        (vehicleUsed
          ? { use: vehicleUsed }
          : {
              different: { reviewed: vehicle.matches.map((m) => m.vehicleId), reason: vehicleReason.trim() || null },
              vinReason: vehicle.vinWarnings.length > 0 ? vinReason.trim() : undefined,
            }),
    );
  };

  return (
    <section className={own.questions} aria-labelledby="entry-questions-title">
      <h2 id="entry-questions-title" ref={heading} tabIndex={-1}>
        Before this is saved: {count} {count === 1 ? 'question' : 'questions'}
      </h2>
      <p className={own.quiet}>
        Nothing is saved yet. Some of this report may be on file already. With your answers it is saved as a draft, to
        look over before you send it on.
      </p>
      {questions.other && (
        <p className={own.entryError}>
          A question came back that this page cannot ask. Go back to the page, and start with a blank report if it comes
          again.
        </p>
      )}

      {asked.map((q) => {
        const a = answers[q.ref];
        const name = labelOf(q.ref);
        return (
          <fieldset key={q.ref} className={own.question}>
            <legend>
              Is <strong>{name}</strong> on file already?
            </legend>
            {q.problem.matches.length > 0 && (
              <MatchList>
                {q.problem.matches.map(({ candidate }) => {
                  const used = a && 'use' in a && a.use.id === candidate.nameId;
                  return (
                    <MatchCard
                      key={candidate.nameId}
                      candidate={candidate}
                      actions={
                        <Button
                          variant={used ? 'primary' : 'secondary'}
                          aria-pressed={used}
                          onPress={() =>
                            setAnswers((all) => ({
                              ...all,
                              [q.ref]: {
                                use: {
                                  id: candidate.nameId,
                                  label: candidateLabel(candidate),
                                  recordNumber: candidate.recordNumber,
                                },
                              },
                            }))
                          }
                        >
                          Use this one
                          <span className="sr-only">
                            {' '}
                            for {name}: No. {candidate.recordNumber}
                          </span>
                        </Button>
                      }
                    />
                  );
                })}
              </MatchList>
            )}
            {q.sameAs.map((s) => (
              <p key={s.ref}>
                {s.action === 3 ? (
                  <span className={own.entryError}>
                    <strong>{name}</strong> and <strong>{labelOf(s.ref)}</strong>, both new on this page, match as one
                    person, and your agency does not file one person twice. Go back and take one of them off.
                  </span>
                ) : (
                  <>
                    <strong>{name}</strong> and <strong>{labelOf(s.ref)}</strong>, both new on this page, may be one
                    person. “Not the same” says they are two.
                  </>
                )}
              </p>
            ))}
            {mustUse(q) ? (
              <p className={own.quiet}>Your agency files a match this strong as the record on file: use it.</p>
            ) : (
              !q.problem.blocked &&
              !mustBeOne(q) && (
                <>
                  <CheckboxField
                    label={`Not the same: ${name} is somebody else`}
                    isSelected={Boolean(a && 'different' in a)}
                    onChange={(on) => setAnswers((all) => ({ ...all, [q.ref]: on ? { different: true } : undefined }))}
                  />
                  {a && 'different' in a && q.problem.reasonRequired && (
                    <TextField
                      label="How you know they are somebody else"
                      value={reasons[q.ref] ?? ''}
                      onChange={(reason) => setReasons((all) => ({ ...all, [q.ref]: reason }))}
                      maxLength={notDuplicateReasonMaxLength}
                      error={missing && !(reasons[q.ref] ?? '').trim() ? 'Your agency asks for the reason.' : undefined}
                      isRequired
                    />
                  )}
                </>
              )
            )}
            {missing && unanswered(q) && !(a && 'different' in a) && (
              <p className={own.entryError}>
                {mustBeOne(q)
                  ? 'Nothing here answers this one: go back to the page and take one of the two off.'
                  : mustUse(q)
                    ? 'Answer this one: use the record on file.'
                    : 'Answer this one: use a record on file, or say it is somebody else.'}
              </p>
            )}
          </fieldset>
        );
      })}

      {vehicle && (
        <fieldset className={own.question}>
          <legend>
            {vehicle.matches.length > 0 ? (
              <>
                Is <strong>{vehicleName}</strong> on file already?
              </>
            ) : (
              <>
                Is the VIN of <strong>{vehicleName}</strong> right?
              </>
            )}
          </legend>
          {vehicle.matches.length > 0 && (
            <MatchList>
              {vehicle.matches.map((candidate) => {
                const used = vehicleUsed?.vehicleId === candidate.vehicleId;
                return (
                  <VehicleMatchCard
                    key={candidate.vehicleId}
                    candidate={candidate}
                    newTab
                    actions={
                      <Button
                        variant={used ? 'primary' : 'secondary'}
                        aria-pressed={used}
                        onPress={() => {
                          setVehicleUsed(candidate);
                          setVehicleDifferent(false);
                        }}
                      >
                        Use this one
                        <span className="sr-only">
                          {' '}
                          for {vehicleName}: No. {candidate.recordNumber}, {vehicleCandidateTitle(candidate)}
                        </span>
                      </Button>
                    }
                  />
                );
              })}
            </MatchList>
          )}
          {vehicleUsed && (
            <p className={own.quiet}>
              The record on file is used as it stands: what you typed of the vehicle is not added to it.
            </p>
          )}
          {vehicle.blocked ? (
            <p className={own.quiet}>
              {vehicle.matches.length > 0
                ? 'Your agency keeps no second vehicle with this VIN: use the one on file, or go back and correct the VIN.'
                : 'Your agency keeps no second vehicle with this VIN. Go back and correct it, or look the vehicle up.'}
            </p>
          ) : (
            vehicle.matches.length > 0 && (
              <>
                <CheckboxField
                  label={`Not the same: ${vehicleName} is another vehicle`}
                  isSelected={vehicleDifferent}
                  onChange={(on) => {
                    setVehicleDifferent(on);
                    if (on) setVehicleUsed(undefined);
                  }}
                />
                {vehicleDifferent && vehicle.reasonRequired && (
                  <TextField
                    label="How you know it is another vehicle"
                    description="Kept as written: leave VINs and plates out."
                    value={vehicleReason}
                    onChange={setVehicleReason}
                    maxLength={vehicleLimits.reason}
                    error={missing && !vehicleReason.trim() ? 'Your agency asks for the reason.' : undefined}
                    isRequired
                  />
                )}
              </>
            )
          )}
          {vehicle.vinWarnings.length > 0 && !vehicle.blocked && !vehicleUsed && (
            <TextField
              label="Why the VIN is right"
              description={`${vehicle.vinWarnings.map(describeVinWarning).join(' ')} Or go back and correct it.`}
              value={vinReason}
              onChange={setVinReason}
              maxLength={vehicleLimits.reason}
              error={missing && !vinReason.trim() ? 'Say why the VIN is right, or go back and correct it.' : undefined}
              isRequired
            />
          )}
          {missing && vehicleOpen && !vehicleDifferent && vehicle.matches.length > 0 && (
            <p className={own.entryError}>
              {vehicle.blocked
                ? 'Answer this one: use the vehicle on file.'
                : 'Answer this one: use a vehicle on file, or say it is another vehicle.'}
            </p>
          )}
        </fieldset>
      )}

      {askedItems.map((q) => {
        const a = itemAnswers[q.ref];
        const name = itemName(q.ref);
        const joined = joinedTo(q.ref);
        return (
          <fieldset key={q.ref} className={own.question}>
            <legend>
              Is <strong>{name}</strong> {q.matches.length > 0 ? 'on file already?' : 'on this page twice?'}
            </legend>
            {q.matches.length > 0 && (
              <>
                <p className={own.quiet}>
                  {q.matches.length === 1 ? 'An item' : 'Items'} in the property index may be this one. If it is the
                  same item, use the record on file: this report is then added to it
                  {itemOf(q.ref)?.weapon ? '' : ', with the value you typed'}. A color or a serial number you typed is
                  not added to its record.
                </p>
                <MatchList>
                  {q.matches.map((candidate) => {
                    const used = a && 'use' in a && a.use.propertyItemId === candidate.propertyItemId;
                    return (
                      <ItemMatchCard
                        key={candidate.propertyItemId}
                        candidate={candidate}
                        newTab
                        actions={
                          <Button
                            variant={used ? 'primary' : 'secondary'}
                            aria-pressed={used}
                            onPress={() => setItemAnswers((all) => ({ ...all, [q.ref]: { use: candidate } }))}
                          >
                            Use this one
                            <span className="sr-only">
                              {' '}
                              for {name}: No. {candidate.recordNumber}, {candidateTitle(candidate)}
                            </span>
                          </Button>
                        }
                      />
                    );
                  })}
                </MatchList>
              </>
            )}
            {joined && (
              <p>
                <strong>{itemName(joined)}</strong> is that record too, so the two are saved as one item: with the value
                and “Was it attached to the car?” as given for <strong>{itemName(joined)}</strong>.
              </p>
            )}
            {q.sameAs.map((s) => (
              <p key={s.ref}>
                {s.action === 3 ? (
                  <span className={own.entryError}>
                    <strong>{name}</strong> and <strong>{itemName(s.ref)}</strong>, both new on this page, match as one
                    item. Go back and take one of them off.
                  </span>
                ) : (
                  <>
                    <strong>{name}</strong> and <strong>{itemName(s.ref)}</strong>, both new on this page, may be one
                    item. “Not the same” says they are two.
                  </>
                )}
              </p>
            ))}
            {!itemsMustBeOne(q) && (
              <>
                <CheckboxField
                  label={`Not the same: ${name} is another item`}
                  isSelected={Boolean(a && 'different' in a)}
                  onChange={(on) =>
                    setItemAnswers((all) => ({ ...all, [q.ref]: on ? { different: true } : undefined }))
                  }
                />
                {a && 'different' in a && q.reasonRequired && (
                  <TextField
                    label="How you know it is another item"
                    description="Leave serial numbers out of the reason."
                    value={itemReasons[q.ref] ?? ''}
                    onChange={(reason) => setItemReasons((all) => ({ ...all, [q.ref]: reason }))}
                    maxLength={propertyLimits.notDuplicateReason}
                    error={
                      missing && !(itemReasons[q.ref] ?? '').trim() ? 'Your agency asks for the reason.' : undefined
                    }
                    isRequired
                  />
                )}
              </>
            )}
            {missing && itemUnanswered(q) && !(a && 'different' in a) && (
              <p className={own.entryError}>
                {q.matches.length > 0
                  ? 'Answer this one: use a record on file, or say it is another item.'
                  : 'Answer this one: say they are two items, or go back and take one off.'}
              </p>
            )}
          </fieldset>
        );
      })}

      {questions.reports.length > 0 && (
        <fieldset className={own.question}>
          <legend>Is this the same event as a report on file?</legend>
          <ul className={own.reports}>
            {questions.reports.map((r) => (
              <li key={r.incidentId}>
                <a href={`/app/incidents/${r.incidentId}`} target="_blank" rel="noopener noreferrer">
                  Incident <strong>{r.incidentNum || r.recordNumber}</strong>
                  <ExternalLink aria-hidden="true" width="0.9em" height="0.9em" />
                  <span className="sr-only"> (opens in a new tab)</span>
                </a>{' '}
                <StatusBadge status={r.status} /> <span className={own.quiet}>{reportReasons(r, zone, clock)}</span>
                <CheckboxField
                  label={`Not the same event as incident ${r.incidentNum || r.recordNumber}`}
                  isSelected={otherEvents[r.incidentId] === true}
                  onChange={(on) => setOtherEvents((all) => ({ ...all, [r.incidentId]: on }))}
                />
              </li>
            ))}
          </ul>
          <p className={own.quiet}>
            If it is the same event, open that report and add to it there. This page then saves nothing.
          </p>
          {missing && questions.reports.some((r) => !otherEvents[r.incidentId]) && (
            <p className={own.entryError}>Tick each report that is another event, or open the one that is the same.</p>
          )}
        </fieldset>
      )}

      <div className={own.questionActions}>
        <Button variant="primary" isDisabled={isSending} onPress={send}>
          {isSending ? 'Saving…' : 'Save as draft with these answers'}
        </Button>
        <Button isDisabled={isSending} onPress={onBack}>
          Back to the page
        </Button>
        <p role="status" className={missing && open > 0 ? own.entryError : 'sr-only'}>
          {missing && open > 0 ? `${open} still to answer.` : ''}
        </p>
      </div>
    </section>
  );
}

function reportReasons(m: PossibleDuplicate, zone: string, clock: string) {
  const parts: string[] = [];
  if (m.sameCfsNumber) parts.push(`same CFS number (${m.cfsNumber})`);
  if (m.sameLocationNearTime)
    parts.push(m.minutesApart ? `same location, ${m.minutesApart} min apart` : 'same location and time');
  if (m.occurredOnUtc) parts.push(`occurred ${formatInstant(utcInstant(m.occurredOnUtc), zone, clock)}`);
  if (m.location) parts.push(m.location);
  return parts.join(' · ');
}
