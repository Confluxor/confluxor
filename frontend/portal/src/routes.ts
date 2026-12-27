import { uuid } from './api';

export type Mode = 'admin' | 'user';
export const modes: Record<Mode, string> = { admin: 'Admin', user: 'User' };
export const navigation: Record<Mode, [string, string, string][]> = {
  admin: [['overview','Overview','grid'], ['backlog','Team backlog','list'], ['members','Members & access','users'], ['sources','Work sources','layers'], ['finance','Budgets & usage','wallet'], ['providers','Model comparisons','layers'], ['bedrock-setup','Bedrock setup','shield'], ['quality','Quality & adoption','pulse'], ['governance','Policies & audit','shield'], ['incidents','Incidents','bell'], ['recovery','Recovery','link'], ['setup','System settings','settings']],
  user: [['overview','Overview','grid'], ['projects','Projects','layers'], ['tasks','My work','list'], ['runs','Runs','layers'], ['clarifications','Clarifications','chat'], ['usage','Usage & credits','wallet'], ['quality','Quality & outcomes','pulse'], ['recovery','Recovery','link']],
};

export type Route = { mode: Mode; workspace: string; page: string; args: string[] };
export function route(url: URL): Route {
  const [namespace, area, ...rest] = url.pathname.split('/').filter(Boolean);
  const mode = area === 'admin' || area === 'workspace' || area === 'platform' ? 'admin' : 'user';
  if (namespace !== 'console' || !area) return { mode: 'user', workspace: '', page: 'overview', args: [] };
  // Legacy instance links now lead to the Admin entry and require the same sign-in.
  if (area === 'platform') return { mode, workspace: '', page: 'overview', args: [] };
  if (area !== 'admin' && area !== 'workspace' && area !== 'user' && area !== 'engineer')
    return { mode: 'user', workspace: '', page: 'overview', args: [] };
  const workspace = uuid(rest[0]) ? rest[0].toLowerCase() : '';
  if (!workspace) return { mode, workspace: '', page: 'overview', args: [] };
  const [, page = 'overview', ...args] = rest;
  return { mode, workspace, page, args };
}
export const href = (mode: Mode, workspace = '', page = 'overview', ...args: string[]) =>
  ['/console', mode, ...(uuid(workspace) ? [workspace.toLowerCase(), page, ...args] : [])].join('/');
