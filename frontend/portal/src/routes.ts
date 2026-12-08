import { uuid } from './api';
export type Area = 'platform' | 'workspace' | 'engineer';
export const areas: Record<Area, string> = { platform: 'Platform administration', workspace: 'Workspace administration', engineer: 'Engineering portal' };
export const navigation: Record<Area, [string, string, string][]> = {
  platform: [['overview','Overview','grid'], ['operations','Infrastructure','pulse'], ['providers','Providers & models','layers'], ['finance','Funding & usage','wallet'], ['governance','Governance & trust','shield'], ['incidents','Incidents & recovery','bell'], ['configuration','Configuration','settings']],
  workspace: [['overview','Overview','grid'], ['backlog','Team backlog','list'], ['members','Members & access','users'], ['sources','Work sources','layers'], ['finance','Budgets & usage','wallet'], ['providers','Model comparisons','layers'], ['quality','Quality & adoption','pulse'], ['governance','Policies & audit','shield'], ['incidents','Incidents','bell'], ['recovery','Recovery','link']],
  engineer: [['overview','Overview','grid'], ['tasks','My work','list'], ['runs','Runs','layers'], ['clarifications','Clarifications','chat'], ['usage','Usage & credits','wallet'], ['quality','Quality & outcomes','pulse'], ['recovery','Recovery','link']],
};
export type Route = { area: Area; workspace: string; page: string; args: string[] };
export function route(url: URL): Route {
  const parts = url.pathname.split('/').filter(Boolean).slice(1);
  const area = parts[0] === 'platform' || parts[0] === 'workspace' ? parts[0] : 'engineer';
  const workspace = area === 'platform' ? '' : uuid(parts[1]) ? parts[1].toLowerCase() : '';
  const index = workspace ? 2 : 1;
  const page = parts[index] ?? 'overview';
  return { area, workspace, page, args: parts.slice(index + 1) };
}
export const href = (area: Area, workspace = '', page = 'overview', ...args: string[]) =>
  ['/console', area, ...(area !== 'platform' && uuid(workspace) ? [workspace] : []), page, ...args].join('/');
