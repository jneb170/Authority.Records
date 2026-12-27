// The signed-in user's own to-do list (roadmap 4.4), /api/v1/me/to-dos: lines they typed for themselves, which no request gives to
// anyone else and which are part of no record.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type ToDo = components['schemas']['ToDoDto'];
export type ToDos = components['schemas']['MyToDosDto'];

/** The server's limit (OwnToDo.TextMaxLength). */
export const toDoMaxLength = 200;

/** The open ones, the latest first. Asked when home is shown; a line typed on another device waits for that. */
export const toDosQuery = queryOptions({
  queryKey: ['me', 'to-dos'] as const,
  refetchOnMount: 'always',
  refetchOnWindowFocus: false,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/me/to-dos', { signal })),
});

export const addToDo = (text: string) => unwrap(() => api.POST('/api/v1/me/to-dos', { body: { text } }));

export const tickToDo = (id: string, done: boolean) =>
  unwrap(() => api.PUT('/api/v1/me/to-dos/{id}', { params: { path: { id } }, body: { done } }));
