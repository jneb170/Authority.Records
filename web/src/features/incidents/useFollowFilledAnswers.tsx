// Keeps a draft's filled-in answers in step with what was entered after (roadmap 4.13, entry by type, E13): after a save on
// the report's screen, the answers nobody has chosen are compared with what the report now says (entry/follow.ts) and the
// ones that differ are sent as one request. The server changes an answer only while it is on the report's list, so an
// answer the officer chose is safe from it. The request moves the report's version, so the screen is told both versions.
import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState, type ReactNode } from 'react';
import { api, unwrap } from '../../api/client';
import { locationQuery } from '../../api/lookups';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { incidentKeys, type Incident } from './api';
import { answersToFollow, followedText, type AnswerToFollow } from './entry/follow';
import { incidentNibrsQuery, nibrsCodeListsQuery } from './nibrs/api';

/** The part of the screen whose save the answers followed: what changed is said there. */
export type FollowPlace = 'report' | 'property' | 'nibrs';

const followFilledAnswers = (incidentId: string, answers: AnswerToFollow[]) =>
  unwrap(() =>
    api.POST('/api/v1/incidents/{id}/filled-answers/follow', {
      params: { path: { id: incidentId } },
      body: { answers },
    }),
  );

interface Followed {
  at: FollowPlace;
  text?: string | undefined;
  error?: unknown;
}

export interface FollowFilledAnswers {
  /**
   * After a save. `placeBefore`: the place the report had before it, where the save may have moved it. `read`: the reads
   * that save set going, which the follow waits for; hand them over rather than wait for them first, so `settled` holds
   * from the save on. Resolves to false where an answer should have followed and could not; the notice at `at` says so.
   * Never rejects.
   */
  follow: (at: FollowPlace, placeBefore?: string | null, read?: Promise<unknown>) => Promise<boolean>;
  /** Resolves once a follow set going has answered: a save sent meanwhile would name a version it is about to move. */
  settled: () => Promise<unknown>;
  /** What the last follow at that part changed, or why it could not; nothing otherwise. */
  notice: (at: FollowPlace) => ReactNode;
}

export function useFollowFilledAnswers(
  incident: Incident,
  user: CurrentUser,
  onMoved: (before: string, now: string) => void,
): FollowFilledAnswers {
  const queryClient = useQueryClient();
  const [followed, setFollowed] = useState<Followed>();
  const running = useRef<Promise<unknown>>(Promise.resolve());
  // The places saves moved the report from since its answers were last in step: a follow that failed is made good by the
  // next one, whatever that save was of, and an answer filled in from one of these places is told by its kind.
  const leftPlaces = useRef(new Set<string>());
  const { id } = incident;

  const send = async (at: FollowPlace, placeBefore: string | null | undefined): Promise<boolean> => {
    setFollowed(undefined);
    // The report as the save left it, not as this screen last drew it.
    const now = queryClient.getQueryData<Incident>(incidentKeys.detail(id)) ?? incident;
    if (now.status !== 'Draft' || !hasPermission(user, Permissions.incidentWrite)) return true;
    if (placeBefore) leftPlaces.current.add(placeBefore);
    const inStep = () => {
      leftPlaces.current.clear();
      return true;
    };
    try {
      const nibrs = await queryClient.fetchQuery({ ...incidentNibrsQuery(id), staleTime: 0 });
      const listed = nibrs.filledAnswers?.answers ?? [];
      if (listed.length === 0) return inStep();
      // The kind of the place is its own record's, read only where an answer rests on it, by whoever may read places.
      const asksPlace = listed.some((a) => a.answer === '9') && hasPermission(user, Permissions.locationRead);
      const kindOf = async (locationId: string) => {
        try {
          const place = await queryClient.fetchQuery({ ...locationQuery(locationId), staleTime: 0 });
          return place.premiseTypeCode ?? undefined;
        } catch (error) {
          // A place taken out of the index has no kind any more: another try would not find one, and would hold the open.
          if (isProblem(error, ProblemCodes.notFound)) return undefined;
          throw error;
        }
      };
      const left = asksPlace ? [...leftPlaces.current].filter((place) => place !== now.locationId) : [];
      const readLists = () => queryClient.ensureQueryData(nibrsCodeListsQuery());
      const answers = answersToFollow(
        nibrs,
        {
          premiseType: asksPlace && now.locationId ? await kindOf(now.locationId) : undefined,
          kindsBefore: (await Promise.all(left.map(kindOf))).filter((kind) => kind !== undefined),
        },
        listed.some((a) => a.answer === '33') ? (await readLists()).offenses : [],
      );
      if (answers.length === 0) return inStep();
      // Read before the request, so nothing that is needed to say what followed can fail after it went through.
      const lists = await readLists();
      let result;
      try {
        result = await followFilledAnswers(id, answers);
      } catch (error) {
        // It may have gone through with its answer lost: the screen shows, and goes on from, the report as it is now.
        await queryClient.invalidateQueries({ queryKey: incidentKeys.detail(id) });
        throw error;
      }
      onMoved(result.versionBefore, result.version);
      // The report's version, its NIBRS part, what is missing and its review, all under the report's key.
      await queryClient.invalidateQueries({ queryKey: incidentKeys.detail(id) });
      const text = followedText(result.answers, nibrs, lists);
      if (text) setFollowed({ at, text });
      return inStep();
    } catch (error) {
      setFollowed({ at, error });
      return false;
    }
  };
  const follow: FollowFilledAnswers['follow'] = (at, placeBefore, read) => {
    // One at a time: a second save's follow reads the report as the first one left it. A read that failed is the screen's to
    // say; the follow reads what it needs itself.
    const ready = Promise.all([running.current, read?.catch(() => undefined)]);
    const next = ready.then(() => send(at, placeBefore));
    running.current = next;
    return next;
  };

  return {
    follow,
    settled: () => running.current,
    notice: (at) =>
      followed?.at !== at ? null : followed.error !== undefined ? (
        <ProblemMessage
          error={followed.error}
          action="Saved, but the answers filled in for the state report were not brought in step with it"
          onDismiss={() => setFollowed(undefined)}
          actions={<Button onPress={() => void follow(at)}>Try again</Button>}
        />
      ) : (
        <StatusMessage kind="info" dismissible onDismiss={() => setFollowed(undefined)}>
          {followed.text}
        </StatusMessage>
      ),
  };
}
