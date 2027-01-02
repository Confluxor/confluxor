import { ApiError, record, rows, sameId, uuid } from '../api';

export const pageSize = 50;
export const validProjectName = (value: unknown): value is string => typeof value === 'string' && value.length > 0 && value.length <= 120 &&
  !/^\p{White_Space}|\p{White_Space}$|\p{Cc}/u.test(value);

export function project(value: unknown, workspace: string, principal: string) {
  const row = record(value);
  const { id, owner, name, visibility } = row;
  if (!sameId(row.workspace, workspace) || !uuid(id) || !uuid(owner) || !validProjectName(name) ||
      (visibility !== 'personal' && visibility !== 'shared') || (visibility === 'personal' && !sameId(owner, principal))) {
    throw new ApiError(0, 'The project could not be verified in this workspace.');
  }
  return { id, owner, name, visibility };
}

export function projectPage(value: unknown, workspace: string, principal: string, cursor: string | undefined) {
  const { projects: rawProjects, after, personalCreationAllowed } = record(value);
  const projects = rows(rawProjects).map(row => project(row, workspace, principal));
  if (typeof personalCreationAllowed !== 'boolean' || projects.length > pageSize || (after !== null && (!sameId(after, projects.at(-1)?.id) || projects.length !== pageSize)) ||
      projects.some(row => sameId(row.id, cursor)) || new Set(projects.map(row => row.id.toLowerCase())).size !== projects.length) {
    throw new ApiError(0, 'The project page could not be verified.');
  }
  return { projects, after: uuid(after) ? after : undefined, personalCreationAllowed };
}
