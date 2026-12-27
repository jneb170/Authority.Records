// One citation, every section the classic page shows, in the paper citation's order, with the issue checklist in the
// server's words (Documents/specs/web-citations.md, "Record"). Its own details (number, issue date, description, court,
// place), the defendant with their snapshot, the vehicle, the violation and its flags, the court appearance, the
// officer, the acknowledgement and the state's form fields are edited here under the lock, an issued one only through
// "Correct issued citation…" (CitationEditing.tsx, CitationParts.tsx), and so are its charges and incidents, staged and
// sent with the same save (CitationCharges.tsx, CitationIncidents.tsx); its narratives change while it is edited, each
// saved at once (citationNarratives.ts), and Print opens the state's printed form where there is one. Its NIBRS report is
// shown and corrected in its own section (ArresteeNibrsSection, classic retirement B6). A record type
// the user cannot read is not rendered at all, never as an empty section or "None": the snapshot, vehicle, violation and
// officer are the citation's own record. What only some states' law has (the docket and page of a state's printed form,
// a demand for an earlier hearing) shows only where the server's StateProfile answers say the agency's state has it.
import { useEffect, useState, type ReactNode } from 'react';
import { queryOptions, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useRouterState } from '@tanstack/react-router';
import { Network, Printer } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { api, unwrap } from '../../api/client';
import { locationQuery } from '../../api/lookups';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { LockBadge } from '../../components/LockBadge';
import { NarrativesSection } from '../../components/NarrativesSection';
import buttons from '../../components/Button.module.css';
import { AttachmentsSection } from '../../components/AttachmentsSection';
import { citationAttachmentOwner } from './citationAttachments';
import { citationNibrsOwner } from './citationNibrs';
import { ArresteeNibrsSection, type NibrsDraft } from '../nibrs/arrestee/ArresteeNibrsSection';
import { ArrestWarrants } from '../warrants/ArrestWarrants';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { RestrictionsPanel } from '../../components/RestrictionsPanel';
import { sourceOf, type Source } from '../../components/sourceState';
import { StatusBadge } from '../../components/StatusBadge';
import { StatusMessage } from '../../components/StatusMessage';
import { Form } from '../../components/form';
import { FieldLink } from '../../components/ReadinessChecklist';
import { formatWallClock, formatWallDate, wallClockParts } from '../../time/wallClock';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  citationByNumberQuery,
  citationChargesQuery,
  citationCorrectionsQuery,
  citationKeys,
  citationQuery,
  clearCitationDeleted,
  displayNamesQuery,
  issueCheckQuery,
  picklistLabelsQuery,
  violationFlagsQuery,
  unlessDeleted,
  type Citation,
} from './api';
import { citationFormId, useCitationEditing } from './CitationEditing';
import { citationNarrativeOwner } from './citationNarratives';
import { citationSummary } from './citationSummary';
import { CitationActions, type IssueProblem } from './CitationActions';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { issueTargets } from './issueTargets';
import { StopOnRecord } from '../field-contacts/StopOnRecord';
import { Facts, LocationFact, sections } from './CitationParts';
import styles from './citations.module.css';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';
import { Button } from '../../components/Button';
import { requestHeadingFocus } from '../../layout/focusHeading';
import { formatHeight } from '../names/nameDisplay';
import { Dd } from '../../components/Value';

/** The printed citation's sizes, as the classic header offers them. */
const printSizes = [
  { size: 'letter', label: 'Print citation (letter)' },
  { size: '4', label: 'Print citation (4-inch)' },
] as const;

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function CitationScreen({ id, incidentId }: { id: string; incidentId?: string | undefined }) {
  const queryClient = useQueryClient();
  const notDeleted = unlessDeleted(queryClient, id);
  // Renders again once "Try again" clears the deleted mark (nothing observes the mark itself).
  const [, setRetried] = useState(0);
  const { data: citation, error } = useQuery({
    ...citationQuery(id),
    refetchOnWindowFocus: true,
    // Not once it is deleted from this tab (CitationActions): the read would answer 404.
    enabled: () => uuid.test(id) && notDeleted(),
  });
  // The zone and clock are the agency's: the screen waits for them rather than guess.
  const { data: settings, error: settingsError } = useAgencySettings();
  const notFound = error instanceof ApiProblem && error.code === ProblemCodes.notFound;
  // Once the citation is on screen, a failed re-read (on focus) is shown above it rather than replacing it.
  if (citation && settings)
    return (
      <CitationRecord
        key={citation.id}
        citation={citation}
        settings={settings}
        refreshError={error}
        incidentId={incidentId}
      />
    );
  // Deleted in this tab (CitationActions), and gone from the cache once the list opened: its reads are off, so the
  // mark answers as the server's 404 would (Back to it, or a link from an incident). While the delete is on its way the
  // record is still cached, and shown above.
  if (uuid.test(id) && !notDeleted())
    return (
      <CitationNotFound
        // Restored elsewhere (another tab or user) meanwhile: the mark goes and the citation is read again.
        onRetry={() => {
          clearCitationDeleted(queryClient, id);
          // Asked for outright: once its record has left the cache (the list opened), the query was set up with no
          // fetch allowed, and the mark's going is not a change of options that would start one.
          void queryClient.invalidateQueries({ queryKey: citationKeys.detail(id), exact: true });
          setRetried((n) => n + 1);
          // The button goes with the screen: the next page heading (the citation's, or not found) takes focus.
          requestAnimationFrame(requestHeadingFocus);
        }}
      />
    );
  // Another agency's citation, a deleted one or one never there is a 404.
  if (!uuid.test(id) || notFound) return <CitationNotFound />;
  if (error) return <ProblemMessage error={error} action="Could not load the citation" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  return <p aria-busy="true">Loading the citation…</p>;
}

/** /citations/by-number/{n}: the address Blazor pages and other records know. It replaces itself with the id route. */
export function CitationByNumberScreen({
  recordNumber,
  incidentId,
}: {
  recordNumber: string;
  incidentId?: string | undefined;
}) {
  const n = /^\d{1,18}$/.test(recordNumber) ? Number(recordNumber) : NaN;
  const { data, error } = useQuery({ ...citationByNumberQuery(n), enabled: Number.isSafeInteger(n) });
  const navigate = useNavigate();
  useEffect(() => {
    if (data)
      void navigate({
        to: '/citations/$citationId',
        params: { citationId: data.id },
        search: { incident: incidentId },
        replace: true,
      });
  }, [data, navigate, incidentId]);
  if (!Number.isSafeInteger(n) || (error instanceof ApiProblem && error.code === ProblemCodes.notFound))
    return <CitationNotFound />;
  if (error) return <ProblemMessage error={error} action="Could not load the citation" />;
  return <p aria-busy="true">Loading the citation…</p>;
}

/** The incident a citation was opened from (?incident=), for the breadcrumb. Shared with the incident screens' key. */
const fromIncidentQuery = (id: string) =>
  queryOptions({
    queryKey: ['incidents', 'detail', id],
    queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/incidents/{id}', { signal, params: { path: { id } } })),
  });

function CitationRecord({
  citation,
  settings,
  refreshError,
  incidentId,
}: {
  citation: Citation;
  settings: AgencySettings;
  refreshError: unknown;
  incidentId: string | undefined;
}) {
  const user = useCurrentUser();
  const zone = settings.timeZoneId;
  const clock = settings.timeDisplayFormat;
  const may = (p: string) => hasPermission(user, p);
  const canReadNames = may(Permissions.nameRead);
  const canReadLocations = may(Permissions.locationRead);
  const canReadIncidents = may(Permissions.incidentRead);
  const canReadCharges = may(Permissions.chargeRead);
  const canReadRecords = may(Permissions.recordsRead);

  const snapshot = citation.atTimeOfName;
  const offense = citation.offenseDetails;
  const vehicle = citation.vehicle;
  const officer = citation.officerProfile;
  const title = citation.citationNum ? `Citation ${citation.citationNum}` : `Citation #${citation.recordNumber}`;
  const issuedText = formatWallClock(citation.issueDate, citation.issuedAtZone, clock, citation.issuedAtTimeUnknown);

  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);

  const queryClient = useQueryClient();
  const notDeleted = unlessDeleted(queryClient, citation.id);
  const {
    data: check,
    error: checkError,
    dataUpdatedAt: checkedAt,
  } = useQuery({ ...issueCheckQuery(citation.id), enabled: notDeleted });
  // The server's refusal of an Issue (422 `citation.issue.incomplete`), shown in the checklist in its words until a
  // newer check is read.
  const [refused, setRefused] = useState<{ problems: IssueProblem[]; at: number }>();
  const refusedNow = refused && refused.at === checkedAt ? refused.problems : undefined;
  const namesQuery = displayNamesQuery([
    citation.lockedByUserId,
    citation.createdBy,
    citation.modifiedBy,
    snapshot?.lastCopiedByUserId,
  ]);
  const { data: names } = useQuery({ ...namesQuery, enabled: namesQuery.enabled && canReadRecords });
  const labelsQuery = picklistLabelsQuery([
    citation.courtId,
    snapshot?.sexId,
    snapshot?.raceId,
    snapshot?.ethnicityId,
    snapshot?.driversLicenseStateId,
    vehicle?.plateStateId,
    offense?.violationSourceTypeId,
    offense?.violationGroupId,
    offense?.speedBandId,
  ]);
  const readsLabels = may(Permissions.picklistRead);
  const labelsRead = useQuery({ ...labelsQuery, enabled: labelsQuery.enabled && readsLabels });
  const labels = labelsRead.data;
  const { data: fromIncident } = useQuery({
    ...fromIncidentQuery(incidentId ?? ''),
    enabled: Boolean(incidentId) && canReadIncidents,
  });

  const who = (userId: string | null | undefined) =>
    !userId ? undefined : userId === user.userId ? 'you' : (names?.[userId] ?? undefined);
  const when = (utc: string) => formatInstant(utcInstant(utc), zone, clock);
  const label = (id: string | null | undefined) => (id ? (labels?.[id] ?? 'Not available') : undefined);
  const holderName = who(citation.lockedByUserId);
  // The header (roadmap 4.13) is composed from the parts' own reads, by the same keys and under the same conditions.
  const charges = useQuery({
    ...citationChargesQuery(citation.id),
    enabled: () => canReadCharges && notDeleted(),
  });
  const location = useQuery({
    ...locationQuery(citation.locationId ?? ''),
    enabled: Boolean(citation.locationId) && canReadLocations,
  });
  const readLabels = sourceOf(labelsRead, readsLabels);
  const court: Source<string> =
    readLabels.status === 'read' ? { status: 'read', data: label(citation.courtId) ?? 'Not available' } : readLabels;
  // Stamped by the server on a copy from the name record and on a save of typed details alike: "recorded", not "copied".
  const lastRecorded = snapshot?.lastCopiedAtUtc
    ? [when(snapshot.lastCopiedAtUtc), who(snapshot.lastCopiedByUserId) && `by ${who(snapshot.lastCopiedByUserId)}`]
        .filter(Boolean)
        .join(' ')
    : undefined;
  // Something typed in the NIBRS section and not saved: the page asks before leaving, as for the citation's own fields.
  const [nibrsDraft, setNibrsDraft] = useState<NibrsDraft>({ fields: false, any: false });
  const edit = useCitationEditing(citation, settings, holderName, when, lastRecorded, nibrsDraft);
  // Just created (CitationCreateScreen): said once on this history entry.
  const created = useRouterState({ select: (s) => s.location.state.citationCreated });
  const [createdShown, setCreatedShown] = useState(true);

  const checklist = (
    <IssueChecklist isIssued={citation.isIssued} check={check} error={checkError} refused={refusedNow} />
  );

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          {incidentId && fromIncident ? (
            <>
              <li>
                <Link to="/incidents" search={{}}>
                  Incidents
                </Link>
              </li>
              <li>
                <Link to="/incidents/$incidentId" params={{ incidentId }}>
                  {fromIncident.details.incidentNum}
                </Link>
              </li>
            </>
          ) : (
            <li>
              <Link to="/citations" search={{}}>
                Citations
              </Link>
            </li>
          )}
          <li aria-current="page">Citation #{citation.recordNumber}</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow="Citation"
        pin={{ recordType: 'Citation', recordId: citation.id }}
        title={citation.citationNum || `#${citation.recordNumber}`}
        summary={citationSummary(
          citation,
          {
            charges: sourceOf(charges, canReadCharges),
            court: citation.courtId ? court : undefined,
            location: citation.locationId ? sourceOf(location, canReadLocations) : undefined,
          },
          { issuedAt: issuedText, timeDisplayFormat: clock },
        )}
        meta={
          <>
            <StatusBadge status={citation.isIssued ? 'Issued' : 'Pending'} />
            {citation.needsCorrection && <span className={styles.flag}>Needs correction</span>}
            {citation.isLocked && <LockBadge isYou={citation.lockedByUserId === user.userId} holder={holderName} />}
            <RestrictionsPanel
              type="citations"
              id={citation.id}
              noun="citation"
              recordKey={citationKeys.detail(citation.id)}
            />
          </>
        }
        actions={
          <>
            {/* The state's printed citation, only where the agency's state has one (StateProfile): the server's PDF in a
                new tab, where the browser's viewer prints it or saves it (classic retirement B6; the classic print page,
                which only framed it, went in B6b and its address leads here). Each press is one load, and every load is a logged print; the PDF's route gates on the
                state again and refuses outside it. Nothing is assembled here. */}
            {settings.hasStateCitationForm &&
              printSizes.map(({ size, label }) => (
                <a
                  key={size}
                  className={`${buttons.button} ${buttons.secondary}`}
                  href={`/citations/${citation.recordNumber}/texas-pdf?size=${size}`}
                  target="_blank"
                  rel="noopener noreferrer"
                >
                  <Printer aria-hidden="true" />
                  {label}
                  <span className="sr-only"> (opens in a new tab)</span>
                </a>
              ))}
            {/* GetRecordRelationshipsQuery needs records.read, which a customised role may leave out. */}
            {canReadRecords && (
              <Link
                className={styles.secondaryLink}
                to="/citations/by-number/$recordNumber/relationships"
                params={{ recordNumber: String(citation.recordNumber) }}
              >
                <Network aria-hidden="true" />
                Related records
              </Link>
            )}
          </>
        }
        // Above the four cells, at full size, as on an incident: a lock is read before what the citation says.
        notices={
          <>
            {refreshError !== undefined && refreshError !== null && (
              <ProblemMessage error={refreshError} action="Could not read the newest version of this citation" />
            )}
            {created === citation.recordNumber && createdShown && (
              <StatusMessage kind="success" dismissible onDismiss={() => setCreatedShown(false)}>
                Citation #{citation.recordNumber} created.
              </StatusMessage>
            )}
            {/* Issued without everything it must carry: a warning about the paper the defendant holds. */}
            {citation.isIssued && checklist}
            {edit.top}
          </>
        }
      />
      {!citation.isIssued && checklist}
      {edit.errors}
      <CitationActions
        citation={citation}
        user={user}
        edit={edit}
        onIssueRefused={(problems) => {
          setRefused({ problems, at: checkedAt });
          focusWhenPresent(() => document.getElementById('citation-checklist'));
        }}
      />

      <div className={styles.layout}>
        <div className={styles.column}>
          {/* The defendant's active warrants in this agency's file (roadmap 1.16, D29), as the classic page's line under
              its header showed them (classic retirement B6a): for the defendant as saved, and nothing for a role that
              may not read both warrants and names. A citation serves no warrant. */}
          <ArrestWarrants nameId={citation.defendantNameId} subject="defendant" />
          <Form id={citationFormId} label="Citation" onSubmit={(e) => void edit.submit(e)} className={styles.column}>
            <Card id="citation-details" title="Citation">
              {edit.showFields ? (
                edit.details
              ) : (
                <Facts
                  rows={[
                    [
                      'Citation number',
                      citation.citationNum ? <span className={styles.mono}>{citation.citationNum}</span> : '—',
                    ],
                    ['Issue date and time', issuedText],
                    ['Description', citation.description || '—'],
                    ['Court', label(citation.courtId) ?? '—'],
                    ['Issued', citation.isIssued ? 'Yes' : 'No, pending'],
                  ]}
                />
              )}
            </Card>

            {edit.showFields ? (
              edit.defendant
            ) : (
              <Card
                id="citation-defendant"
                title="Defendant at the time of the citation"
                intro={`As recorded on this citation. Changes here do not change the name record.${lastRecorded ? ` Last recorded ${lastRecorded}.` : ''}`}
              >
                {snapshot ? (
                  <>
                    <Facts
                      rows={[
                        ['Name type', snapshot.nameType],
                        [snapshot.nameType === 'Business' ? 'Business name' : 'Last name', snapshot.lastOrBusinessName],
                        ...(snapshot.nameType === 'Business'
                          ? []
                          : ([
                              ['First name', snapshot.firstName || '—'],
                              ['Middle name', snapshot.middleName || '—'],
                              ['Date of birth', snapshot.dateOfBirth ? formatWallDate(snapshot.dateOfBirth) : '—'],
                              ['Sex', label(snapshot.sexId) ?? '—'],
                              ['Race', label(snapshot.raceId) ?? '—'],
                              ['Ethnicity', label(snapshot.ethnicityId) ?? '—'],
                              ['Height', formatHeight(snapshot.heightInches) ?? '—'],
                              ['Weight', snapshot.weightLbs ? `${snapshot.weightLbs} lb` : '—'],
                              // Masked by the server (***-**-1234); shown exactly as it came.
                              ['SSN', snapshot.socialSecurityNumber || '—'],
                              [
                                'Driver license',
                                snapshot.driversLicenseNumber
                                  ? [snapshot.driversLicenseNumber, label(snapshot.driversLicenseStateId)]
                                      .filter(Boolean)
                                      .join(', ')
                                  : '—',
                              ],
                            ] as [string, ReactNode][])),
                        ['Primary address', snapshot.primaryAddress?.address || '—'],
                      ]}
                    />
                    {canReadNames && citation.defendantNameId && (
                      <p className={styles.linkRow}>
                        <Link to="/names/$nameId" params={{ nameId: citation.defendantNameId }}>
                          Name record
                          {citation.defendantNameRecordNumber ? ` #${citation.defendantNameRecordNumber}` : ''}
                        </Link>
                      </p>
                    )}
                  </>
                ) : (
                  <p className={styles.muted}>No defendant recorded.</p>
                )}
              </Card>
            )}

            <Card id="citation-vehicle" title="Vehicle">
              {edit.showFields ? (
                edit.parts.vehicle
              ) : (
                <Facts
                  rows={[
                    [
                      'Plate',
                      // The state or year is shown even without a number: each may be saved alone.
                      [vehicle?.plateNumber, label(vehicle?.plateStateId), vehicle?.plateYear]
                        .filter(Boolean)
                        .join(', ') || '—',
                    ],
                    ['Model year', vehicle?.modelYear ?? '—'],
                    ['Make', vehicle?.make || '—'],
                    ['Style', vehicle?.style || '—'],
                    ['Color', vehicle?.color || '—'],
                    ['Commercial vehicle', vehicle?.isCommercial ? 'Yes' : 'No'],
                    ['Hazardous material', vehicle?.carriesHazardousMaterial ? 'Yes' : 'No'],
                  ]}
                />
              )}
            </Card>

            <Card id="citation-violation" title="Violation">
              {edit.showFields ? (
                edit.parts.violation
              ) : (
                <>
                  <Facts
                    rows={[
                      ['Violation source', label(offense?.violationSourceTypeId) ?? '—'],
                      ['Section', offense?.violationSection || '—'],
                      ['Violation group', label(offense?.violationGroupId) ?? '—'],
                      ['Primary violation', offense?.primaryViolationDescription || '—'],
                      ['Speed', offense?.speedMph != null ? `${offense.speedMph} mph` : '—'],
                      ['Zone', offense?.zoneMph != null ? `${offense.zoneMph} mph` : '—'],
                      ['Speed band', label(offense?.speedBandId) ?? '—'],
                      ['Other violations', offense?.narrativeOtherViolations || '—'],
                      ['Occurred at', offense?.occurredAtText || '—'],
                    ]}
                  />
                  <h3 className={styles.rowTitle}>Violation flags</h3>
                  <FlagsView flags={citation.violationFlags} />
                </>
              )}
            </Card>

            {canReadLocations && (
              <Card id="citation-place" title="Place">
                {edit.editing ? (
                  edit.place
                ) : (
                  <LocationFact label="Location" id={edit.showFields ? edit.locationId || null : citation.locationId} />
                )}
              </Card>
            )}

            <Card id="citation-court" title="Court appearance">
              {edit.showFields ? (
                edit.parts.court
              ) : (
                <>
                  <Facts
                    rows={[
                      [
                        'Date and time',
                        // A wall-clock time with its zone, the court's docket time, never resolved to an instant.
                        offense?.courtAppearanceDateTime
                          ? formatWallClock(offense.courtAppearanceDateTime, citation.courtAppearanceZone, clock)
                          : '—',
                      ],
                      // Only where the state's law lets the demand lift the minimum days (StateProfile).
                      ...(settings.citationMinimumWaivedOnEarlierHearingDemand
                        ? ([
                            [
                              'Defendant demanded an earlier hearing',
                              offense?.defendantDemandedEarlierHearing ? 'Yes' : 'No',
                            ],
                          ] as [string, ReactNode][])
                        : []),
                    ]}
                  />
                  {canReadLocations && (
                    <LocationFact label="Appearance location" id={offense?.courtAppearanceLocationId} />
                  )}
                </>
              )}
            </Card>

            <Card id="citation-officer" title="Officer or complainant">
              {edit.showFields ? (
                edit.parts.officer
              ) : (
                <Facts
                  rows={[
                    ['Officer name', officer?.officerName || '—'],
                    ['Title', officer?.title || '—'],
                    ['Badge or ID', officer?.badgeOrIdentifier || '—'],
                    ['Unit', officer?.unitNumber || '—'],
                    // The name record is another record type: shown only for name.read.
                    ...(officer?.sourceNameId && canReadNames
                      ? ([
                          [
                            'Taken from',
                            <Link key="source" to="/names/$nameId" params={{ nameId: officer.sourceNameId }}>
                              Name record
                              {officer.sourceNameRecordNumber ? ` #${officer.sourceNameRecordNumber}` : ''}
                            </Link>,
                          ],
                        ] as [string, ReactNode][])
                      : []),
                  ]}
                />
              )}
            </Card>

            <Card id="citation-acknowledgement" title="Acknowledgement and bond">
              {edit.showFields ? (
                edit.parts.acknowledgement
              ) : (
                <Facts
                  rows={[
                    [
                      'Affidavit signed',
                      offense?.affidavitSignedDate ? formatWallDate(offense.affidavitSignedDate) : '—',
                    ],
                    ['Complainant signature', offense?.complainantSignatureText || '—'],
                    ['Defendant signature', offense?.defendantSignatureText || '—'],
                    ['Receipt number', offense?.receiptNumber || '—'],
                    ['Accepted bond notes', offense?.acceptedBondNotes || '—'],
                  ]}
                />
              )}
            </Card>

            {/* The state's own form fields: where the agency's state has its own printed citation (the server's
              StateProfile, hasStateCitationForm), or where the record already holds them, then read only. */}
            {(settings.hasStateCitationForm ||
              citation.texasDetails?.docketNumber ||
              citation.texasDetails?.pageNumber) && (
              <Card id="citation-state-form" title="State form fields">
                {edit.showFields ? (
                  edit.parts.stateForm
                ) : (
                  <Facts
                    rows={[
                      ['Docket number', citation.texasDetails?.docketNumber || '—'],
                      ['Page number', citation.texasDetails?.pageNumber || '—'],
                    ]}
                  />
                )}
              </Card>
            )}
          </Form>

          {/* The motor vehicle stop it came from (roadmap 1.17, A5), where the agency's state asks for a stop's data. */}
          {notDeleted() && (
            <StopOnRecord
              record={{
                type: 'Citation',
                id: citation.id,
                fromMotorVehicleStop: citation.fromMotorVehicleStop ?? null,
                stopDataMissing: citation.stopDataMissing ?? false,
                needs: {
                  time: citation.issuedAtTimeUnknown,
                  place: !citation.locationId,
                  // As the server reads a citation's vehicle (StopSource.VehicleAsync): a plate or a description.
                  vehicle: ![
                    vehicle?.plateNumber,
                    vehicle?.modelYear,
                    vehicle?.make,
                    vehicle?.style,
                    vehicle?.color,
                  ].some(Boolean),
                },
                day: wallClockParts(citation.issueDate)?.date,
                hasCharges: false,
                officer: officer?.officerName || undefined,
                blocked:
                  snapshot?.nameType === 'Business'
                    ? 'The citation names a business, which cannot be the driver of a stop.'
                    : !snapshot && !citation.defendantNameId
                      ? 'Add the defendant first: they are the stop’s driver.'
                      : undefined,
              }}
              settings={settings}
              isEditing={edit.editing}
            />
          )}

          {/* A citation not yet issued is edited, not corrected, so it has none. */}
          {citation.isIssued && (
            <CorrectionsSection citationId={citation.id} when={when} userId={user.userId} enabled={notDeleted} />
          )}
          {canReadCharges && edit.parts.charges}
          {canReadIncidents && edit.parts.incidents}
          {/* NIBRS (roadmap 1.2; classic retirement B6): the arrestee fields and the incidents' switches change while
              the citation is edited, each sent at once; the state's answers take no lock. A deleted citation has none. */}
          {notDeleted() && (
            <section className={styles.card} aria-labelledby="sec-nibrs">
              <h2 id="sec-nibrs" className={styles.cardTitle} tabIndex={-1}>
                NIBRS
              </h2>
              <ArresteeNibrsSection
                owner={citationNibrsOwner(citation.id, user, notDeleted)}
                user={user}
                settings={settings}
                editing={edit.editing}
                onActivity={edit.lock.noteActivity}
                onDraft={setNibrsDraft}
              />
            </section>
          )}
          {canReadRecords && (
            <Card id="citation-narratives" title="Narratives">
              <NarrativesSection
                owner={citationNarrativeOwner(citation.id, user, {
                  // Pending, or issued and being corrected: the server takes either (owner ruling, PR 8).
                  isEditing: edit.editing,
                  onActivity: edit.lock.noteActivity,
                  enabled: notDeleted,
                  offersModify: edit.offersModify,
                })}
                user={user}
                settings={settings}
                addTitleId="citation-narrative-title"
                headingId="citation-narratives-title"
              />
            </Card>
          )}
          {/* Files (roadmap 1.8): withheld, not shown empty, without records.read. Changed only while edited (A12). */}
          {canReadRecords && (
            <Card id="citation-attachments" title="Attachments">
              <AttachmentsSection
                owner={citationAttachmentOwner(citation.id, user, {
                  isEditing: edit.editing,
                  offersModify: edit.offersModify,
                  onActivity: edit.lock.noteActivity,
                  enabled: notDeleted,
                })}
                user={user}
                settings={settings}
                headingId="citation-attachments-title"
              />
            </Card>
          )}
        </div>

        <aside className={styles.card} aria-labelledby="citation-facts-title">
          <h2 id="citation-facts-title" className={styles.cardTitle}>
            Record
          </h2>
          <dl className={styles.facts}>
            <dt>Record #</dt>
            <Dd className={styles.mono}>{citation.recordNumber}</Dd>
            <dt>Status</dt>
            <Dd>{citation.isIssued ? 'Issued' : 'Pending'}</Dd>
            <dt>Created</dt>
            <Dd>
              {when(citation.createdAtUtc)}
              {who(citation.createdBy) && <span className={styles.by}> by {who(citation.createdBy)}</span>}
            </Dd>
            {citation.modifiedBy && (
              <>
                <dt>Updated</dt>
                <Dd>
                  {when(citation.updatedAtUtc)}
                  {who(citation.modifiedBy) && <span className={styles.by}> by {who(citation.modifiedBy)}</span>}
                </Dd>
              </>
            )}
          </dl>
        </aside>
      </div>
      {edit.dialogs}
    </>
  );
}

/**
 * The flags ticked on the citation, by the catalogue's labels and in its sections (GET /citations/violation-flags); one a
 * charge brought says so. Until the catalogue is read, the keys as the server names them.
 */
function FlagsView({ flags }: { flags: Citation['violationFlags'] }) {
  const { data: catalogue } = useQuery(violationFlagsQuery());
  if (!flags || flags.length === 0) return <p className={styles.muted}>No violation flags.</p>;
  const source = new Map(flags.map((f) => [f.key as string, f.source]));
  const named = (key: string, text: string) => (source.get(key) === 'Charge' ? `${text} (from a charge)` : text);
  if (!catalogue)
    return (
      <ul className={styles.flags}>
        {flags.map((f) => (
          <li key={f.key} className={styles.flag}>
            {named(f.key, f.key)}
          </li>
        ))}
      </ul>
    );
  // A stored flag the catalogue does not name is still shown, by its key, never dropped.
  const known = new Set(catalogue.map((f) => f.key as string));
  const unknown = flags.filter((f) => !known.has(f.key)).map((f) => named(f.key, f.key));
  return (
    <Facts
      rows={[
        ...sections(catalogue)
          .map(([title, items]) => [title, items.filter((f) => source.has(f.key))] as const)
          .filter(([, items]) => items.length > 0)
          .map(([title, items]): [string, ReactNode] => [title, items.map((f) => named(f.key, f.label)).join(', ')]),
        ...(unknown.length > 0 ? ([['Other', unknown.join(', ')]] as [string, ReactNode][]) : []),
      ]}
    />
  );
}

/**
 * The issue checklist, from GET /citations/{id}/issue-check: the server's messages, never a requirement worked out
 * here (the state's and the agency's, CitationIssueRequiredFields and CitationMinimumDaysToAppearance).
 */
function IssueChecklist({
  isIssued,
  check,
  error,
  refused,
}: {
  isIssued: boolean;
  check: { problems: { code: string; message: string }[]; warnings: { code: string; message: string }[] } | undefined;
  error: unknown;
  /** The problems of an Issue the server just refused, in its words: they take the checklist's place. */
  refused?: IssueProblem[] | undefined;
}) {
  if (error && !refused)
    return <ProblemMessage error={error} action="Could not check what this citation still needs" />;
  if (!check && !refused) return null;
  const problems = refused ?? check?.problems ?? [];
  const warnings = check?.warnings ?? [];
  return (
    <section id="citation-checklist" tabIndex={-1} aria-labelledby="citation-checklist-title">
      <h2 id="citation-checklist-title" className="sr-only">
        Issue checklist
      </h2>
      {isIssued && problems.length > 0 ? (
        <StatusMessage kind="error">
          This citation was issued without everything a citation must carry. Its printed copy is marked &ldquo;Draft –
          not valid&rdquo;. Correct it, or deal with it as your agency&rsquo;s procedure says.
          <ul className={styles.checklist}>
            {problems.map((p) => (
              <li key={p.code}>
                <FieldLink targets={issueTargets(p.code)}>{p.message}</FieldLink>
              </li>
            ))}
          </ul>
        </StatusMessage>
      ) : !isIssued && refused ? (
        <StatusMessage kind="error" title="The citation was not issued">
          Before it can be issued:
          <ul className={styles.checklist}>
            {problems.map((p) => (
              <li key={p.code}>
                <FieldLink targets={issueTargets(p.code)}>{p.message}</FieldLink>
              </li>
            ))}
          </ul>
        </StatusMessage>
      ) : !isIssued && problems.length > 0 ? (
        <StatusMessage kind="info">
          Before this citation can be issued:
          <ul className={styles.checklist}>
            {problems.map((p) => (
              <li key={p.code}>
                <FieldLink targets={issueTargets(p.code)}>{p.message}</FieldLink>
              </li>
            ))}
          </ul>
        </StatusMessage>
      ) : (
        !isIssued && <StatusMessage kind="success">Ready to issue.</StatusMessage>
      )}
      {warnings.length > 0 && (
        <StatusMessage kind="warning">
          <ul className={styles.checklist}>
            {warnings.map((w) => (
              <li key={w.code}>
                <FieldLink targets={issueTargets(w.code)}>{w.message}</FieldLink>
              </li>
            ))}
          </ul>
        </StatusMessage>
      )}
    </section>
  );
}

function Card({ id, title, intro, children }: { id: string; title: string; intro?: string; children: ReactNode }) {
  return (
    <section className={styles.card} aria-labelledby={`${id}-title`}>
      <h2 id={`${id}-title`} className={styles.cardTitle} tabIndex={-1}>
        {title}
      </h2>
      {intro && <p className={styles.cardIntro}>{intro}</p>}
      {children}
    </section>
  );
}

/** Formats a UTC instant in the agency's zone and clock. */
type When = (utc: string) => string;

/**
 * The changes saved to the issued citation (GET /citations/{id}/corrections), newest first, with who made each and why:
 * the history an issued citation keeps because a change to it does not change the defendant's copy.
 */
function CorrectionsSection({
  citationId,
  when,
  userId,
  enabled,
}: {
  citationId: string;
  when: When;
  userId: string;
  enabled: () => boolean;
}) {
  const { data, error } = useQuery({ ...citationCorrectionsQuery(citationId), enabled });
  return (
    <Card id="citation-corrections" title="Corrections after issue">
      {error ? (
        <ProblemMessage error={error} action="Could not load the corrections" />
      ) : !data ? (
        <p aria-busy="true">Loading the corrections…</p>
      ) : data.length === 0 ? (
        <p className={styles.muted}>Not changed since it was issued.</p>
      ) : (
        <ul className={styles.rows}>
          {data.map((c) => (
            <li key={c.correctionId}>
              <span className={styles.rowTitle}>{c.reason ?? 'No reason given'}</span>
              <span className={styles.rowMeta}>
                {when(c.correctedAtUtc)} by {c.userId === userId ? 'you' : (c.userName ?? 'another user')}
              </span>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}

/** As the Blazor RecordNotFound: say so, and lead back to the list. */
function CitationNotFound({ onRetry }: { onRetry?: () => void }) {
  useEffect(() => {
    document.title = 'Citation not found — Authority Records';
  }, []);
  return (
    <>
      <PageHeader
        eyebrow="Citations"
        title="Citation not found"
        meta={
          onRetry
            ? 'This citation was deleted here. If it has been restored since, try again.'
            : 'There is no citation at this address, or it is not in your agency.'
        }
      />
      <OtherAgencyHint />
      <div className={styles.linkRow}>
        {onRetry && <Button onPress={onRetry}>Try again</Button>}
        <Link to="/citations" search={{}}>
          Back to citations
        </Link>
      </div>
    </>
  );
}
