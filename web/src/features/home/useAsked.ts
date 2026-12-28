// A read a page makes only for some people or on some pages. A query that is not enabled still hands back what the cache
// holds of an earlier page (its data, and its error), so turning a part of the page off would leave it standing: here a
// read that is not asked for has no answer, is not loading and has not failed.
import { useQuery, type QueryKey, type UseQueryOptions } from '@tanstack/react-query';

const notAsked = {
  data: undefined,
  error: null,
  isError: false,
  isFetching: false,
  isLoading: false,
  isPaused: false,
  isPending: false,
} as const;

export function useAsked<T, K extends QueryKey>(query: UseQueryOptions<T, Error, T, K>, asked: boolean) {
  const answer = useQuery({ ...query, enabled: asked });
  return asked ? answer : notAsked;
}
