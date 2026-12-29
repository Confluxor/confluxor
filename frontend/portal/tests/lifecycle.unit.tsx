import { pendingResponse } from './pending-response';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { webcrypto } from 'node:crypto';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { App } from '../src/app';
import { record } from '../src/api';
import * as auth from '../src/auth';
import { createScope, DataScope, useRead } from '../src/session';
import { CandidateReview } from '../src/pages/engineering-review';

const first = '00000000-0000-0000-0000-000000000001';
const other = '00000000-0000-0000-0000-000000000002';
const actor = '00000000-0000-0000-0000-000000000003';
const task = '00000000-0000-0000-0000-000000000004';
const run = '00000000-0000-0000-0000-000000000005';
const proof = 'a'.repeat(64);
const issuer = 'https://issuer.test';
const origin = 'https://console.test';
const base = '/api/v1/workspaces/' + first;
const path = base + '/backlog/' + task + '/runs/' + run;
const json = (value: unknown, status = 200) => new Response(status === 204 ? null : JSON.stringify(value), { status });

beforeEach(() => {
  vi.stubGlobal('crypto',webcrypto);
  vi.spyOn(window,'scrollTo').mockImplementation(() => undefined);
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; this.dispatchEvent(new Event('close')); };
});
afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); history.replaceState(null,'','/'); });

const startSignIn = auth.signIn;
/** Runs the real redirect, callback and code exchange. Only the browser navigation is simulated. */
function oauth(expiresIn = 600, canReadIdentity = true) {
  vi.spyOn(auth,'signIn').mockImplementation(async (signal,purpose = 'session',native = false) => {
    let target = '';
    const completed = await startSignIn(signal,purpose,native,url => { target = url; });
    if (completed) return completed;
    history.replaceState(null,'','/console/callback?code=fixture-code&state='+new URL(target).searchParams.get('state'));
    const { ok, returnTo } = await auth.callback();
    history.replaceState(null,'',returnTo);
    if (!ok) throw new Error('Fixture sign-in failed');
    return auth.takeCompletedSignIn(purpose) ?? null;
  });
  return (url: string) => {
    if (url.endsWith('/registration')) return json({issuer,discovery:issuer+'/metadata',authorizationEndpoint:issuer+'/authorize',tokenEndpoint:issuer+'/token',
      redirectUri:origin+'/console/callback',clientId:'synthetic',resource:'urn:confluxor',resourceParameter:'resource',scope:canReadIdentity ? 'identity:read workspace:read' : 'workspace:read'});
    if (url.endsWith('/metadata')) return json({issuer,authorization_endpoint:issuer+'/authorize',token_endpoint:issuer+'/token',code_challenge_methods_supported:['S256']});
    if (url.endsWith('/token')) return json({token_type:'bearer',access_token:'fixture-secret',expires_in:expiresIn});
    if (url.endsWith('/identity')) return json({principalId:actor});
  };
}
it('legacy platform entry shares sign-in and cannot materialize instance authority', async () => {
  history.replaceState(null,'','/console/platform/configuration');
  const provider = oauth();
  const fetch = vi.spyOn(globalThis,'fetch').mockImplementation(async input => {
    const response = provider(String(input));
    if (String(input).includes('/session/workspaces?')) return json({entries:[], nextAfter:null, asOfUtc:'2026-12-09T00:00:00Z'});
    if (!response) throw new Error('Unexpected legacy management request');
    return response;
  });
  render(<App/>);
  expect(location.pathname).toBe('/console/admin');
  expect(screen.queryByLabelText('Management credential')).toBeNull();
  fireEvent.click(screen.getByRole('button',{name:'Sign in'}));
  await screen.findByRole('heading',{name:'Choose a workspace'});
  expect(screen.queryByRole('link',{name:'System settings'})).toBeNull();
  await waitFor(()=>expect(new Set(fetch.mock.calls.map(([url]) => String(url)).filter(url => url.includes('/api/')))).toEqual(new Set([
    origin+'/api/v1/identity', origin+'/api/v1/session/workspaces?limit=50', origin+'/api/v1/session/capabilities',
  ])));
});
it('switches modes with one identity and revalidates authority before remounting Admin', async () => {
  history.replaceState(null,'','/console/admin/'+first+'/setup');
  const provider = oauth();
  let role = 1;
  let holdMembership = false;
  let finishMembership: ((value: Response) => void) | undefined;
  const grant = () => json({ workspace:first,principal:actor,role,status:1,revision:role === 1 ? 1 : 2 });
  const fetch = vi.spyOn(globalThis,'fetch').mockImplementation(async input => {
    const url = String(input);
    const oauthResult = provider(url);
    if (oauthResult) return oauthResult;
    if (url.endsWith('/membership')) {
      if (holdMembership) return new Promise(resolve => { finishMembership = resolve; });
      return grant();
    }
    return json([]);
  });
  render(<App/>);
  fireEvent.click(screen.getByRole('button',{name:'Sign in'}));
  await screen.findByRole('heading',{name:'System settings'});
  fireEvent.change(screen.getByRole('searchbox'),{target:{value:'Sampling'}});
  expect(screen.queryByText('Provider registration, endpoint recipients and enablement')).toBeNull();
  fireEvent.click(screen.getByRole('link',{name:'User mode'}));
  await screen.findByRole('heading',{name:'Engineering overview'});
  const admin = screen.getByRole('link',{name:'Admin mode'});
  holdMembership = true;
  role = 0;
  fireEvent.click(admin);
  expect(screen.queryByRole('link',{name:'Members & access'})).toBeNull();
  await waitFor(() => expect(finishMembership).toBeDefined());
  finishMembership?.(grant());
  await screen.findByRole('heading',{name:'Workspace administration denied'});
  expect(screen.queryByRole('link',{name:'Members & access'})).toBeNull();
  expect(fetch.mock.calls.filter(([url]) => String(url).endsWith('/membership'))).toHaveLength(3);
  expect(fetch.mock.calls.filter(([url]) => String(url).endsWith('/token'))).toHaveLength(1);
});
it('clears tenant data when a concealed refusal is confirmed by the membership endpoint', async () => {
  history.replaceState(null,'','/console/user/'+first+'/tasks');
  const provider = oauth();
  let revoked = false;
  const fetch = vi.spyOn(globalThis,'fetch').mockImplementation(async input => {
    const url = String(input);
    const oauthResult = provider(url);
    if (oauthResult) return oauthResult;
    if (url.endsWith('/membership')) return revoked ? json({},404) : json({ workspace:first,principal:actor,role:0,status:1,revision:1 });
    if (url.includes('/backlog?')) return revoked ? json({},404) : json([{id:task,revision:'source-1',issue:{key:'ENG-1',title:'Private scoped task',status:'Open'}}]);
    throw new Error('Unexpected exit from fixture');
  });
  render(<App/>);
  fireEvent.click(screen.getByRole('button',{name:'Sign in'}));
  await screen.findByText('Private scoped task');
  revoked = true;
  fireEvent.click(screen.getByRole('button',{name:'Refresh'}));
  await screen.findByRole('heading',{name:'Workspace unavailable'});
  expect(screen.queryByText('Private scoped task')).toBeNull();
  expect(fetch.mock.calls.filter(([url]) => String(url).endsWith('/membership'))).toHaveLength(2);
});
it('isolates cached query state and discards an ignored abort from an old workspace', async () => {
  let resolveOld: (value: Response) => void = () => undefined;
  const fetch = vi.spyOn(globalThis,'fetch').mockImplementation(input => String(input).includes(first) ?
    new Promise(resolve => { resolveOld = resolve; }) : Promise.resolve(json({ title:'Target workspace' })));
  const lifetime = new AbortController();
  const previous = createScope('previous',first,vi.fn(),lifetime.signal);
  const next = createScope('current',other,vi.fn(),lifetime.signal);
  function Projection({ id }: {id:string}) {
    const data = useRead('/api/v1/workspaces/'+id+'/backlog',record);
    return <p>{String(data.data?.title ?? 'Loading current workspace')}</p>;
  }
  const {rerender} = render(<DataScope key={first} scope={previous.scope}><Projection id={first}/></DataScope>);
  await waitFor(() => expect(fetch).toHaveBeenCalledTimes(1));
  previous.dispose();
  rerender(<DataScope key={other} scope={next.scope}><Projection id={other}/></DataScope>);
  await screen.findByText('Target workspace');
  resolveOld(json({ title:'Previous workspace secret' }));
  expect(screen.queryByText('Previous workspace secret')).toBeNull();
  expect(fetch.mock.calls[0]![1]?.signal?.aborted).toBe(true);
});
it('distinct approval and publish actions preserve the exact reviewed manifest', async () => {
  const calls: string[] = [];
  const fetch = vi.spyOn(globalThis,'fetch').mockImplementation(async (input,init) => {
    const target = new URL(String(input), origin).pathname;
    if (init?.method === 'POST') {
      calls.push(target);
      return target.endsWith('/approve') ? json(null,204) : json({ outcome:'Draft receipt' });
    }
    if (target.endsWith('/review')) return json({
      changes:[{path:'fixture.txt',before:{encoding:'utf-8',content:'before'},after:{encoding:'utf-8',content:'after'}}],
      reportDigest:proof,evidence:{ run,taskRevision:'source-1',diffDigest:proof,baseRevisions:{ fixture:'sha' } },
    });
    return json({digest:proof,manifest:{workspace:first,task,run,taskRevision:'source-1',diffDigest:proof,reportDigest:proof,git:{repositoryKey:'fixture',baseCommit:'sha'}}});
  });
  const scope = createScope('synthetic',first,vi.fn(),new AbortController().signal);
  render(<DataScope scope={scope.scope}><CandidateReview path={path} task={task} run={run} revision="source-1"/></DataScope>);
  fireEvent.click(screen.getByRole('button',{name:'Load candidate and manifest'}));
  await screen.findByText('fixture.txt');
  expect(calls).toEqual([]);
  fireEvent.click(screen.getByRole('checkbox'));
  const approve = screen.getByRole('button',{name:'Approve exact manifest'});
  fireEvent.click(approve);
  fireEvent.click(approve);
  await screen.findByText('Exact manifest approved. Publication is ready for a separate request.');
  expect(calls).toEqual([path+'/candidate/publication/'+proof+'/approve']);
  fireEvent.click(screen.getByRole('button',{name:'Publish approved draft'}));
  fireEvent.click(within(screen.getByRole('dialog')).getByRole('button',{name:'Confirm'}));
  await screen.findByText('Draft receipt');
  expect(calls).toEqual([path+'/candidate/publication/'+proof+'/approve',path+'/candidate/publication/'+proof+'/publish']);
  expect(fetch.mock.calls.every(([,init]) => init?.redirect === 'error')).toBe(true);
});

it.each([401,403,404])('keeps a signed-in workspace member out of Admin after a %i management check', async denial => {
  history.replaceState(null,'','/console/admin/'+first+'/setup');
  const provider = oauth();
  const fetch = vi.spyOn(globalThis,'fetch').mockImplementation(async input => {
    const url = String(input);
    const oauthResult = provider(url);
    if (oauthResult) return oauthResult;
    if (url.endsWith('/membership')) return json({ workspace:first,principal:actor,role:1,status:1,revision:1 });
    if (url.endsWith('/members?limit=1')) return json({},denial);
    if (url.includes('/backlog?') || url.endsWith('/questions') || url.includes('/runs?')) return json([]);
    throw new Error('Unexpected request');
  });
  render(<App/>);
  fireEvent.click(screen.getByRole('button',{name:'Sign in'}));
  await screen.findByRole('heading',{name:'Workspace administration denied'});
  expect(screen.queryByRole('link',{name:'Members & access'})).toBeNull();
  expect(screen.queryByRole('heading',{name:'System settings'})).toBeNull();
  fireEvent.click(screen.getByRole('link',{name:'User mode'}));
  await screen.findByRole('heading',{name:'Engineering overview'});
  expect(fetch.mock.calls.filter(([url]) => String(url).endsWith('/token'))).toHaveLength(1);
});

it('opens a provisioned workspace and makes an invited principal accept the recorded revision before User content', async () => {
  history.replaceState(null,'','/console/user');
  const provider = oauth();
  let accepted = false;
  const commands: string[] = [];
  vi.spyOn(globalThis,'fetch').mockImplementation(async (input,init) => {
    const url = String(input);
    const oauthResult = provider(url);
    if (oauthResult) return oauthResult;
    if (url.endsWith('/membership')) return json({ workspace:first,principal:actor,role:0,status:accepted ? 1 : 0,revision:accepted ? 4 : 3 });
    if (url.includes('/invitations/accept')) {
      if (init?.method !== 'POST' || !url.endsWith('revision=3')) return json({},409);
      commands.push(url);
      accepted = true;
      return json(null,204);
    }
    if (!accepted) throw new Error('Invited member requested protected User data');
    return json([]);
  });
  render(<App/>);
  fireEvent.click(screen.getByRole('button',{name:'Sign in'}));
  await screen.findByRole('heading',{name:'Choose a workspace'});
  const open = screen.getByRole('button',{name:'Open workspace'}) as HTMLButtonElement;
  expect(open.disabled).toBe(true);
  fireEvent.change(screen.getByLabelText('Workspace ID'),{target:{value:first}});
  fireEvent.click(open);
  await screen.findByRole('heading',{name:'Workspace invitation'});
  expect(screen.queryByRole('heading',{name:'Engineering overview'})).toBeNull();
  fireEvent.click(screen.getByRole('button',{name:'Accept invitation'}));
  await screen.findByRole('heading',{name:'Engineering overview'});
  expect(commands).toEqual([origin + base + '/invitations/accept?revision=3']);
  fireEvent(window,new Event('pagehide'));
  expect(screen.queryByRole('heading',{name:'Engineering overview'})).toBeNull();
  expect(screen.getByRole('button',{name:'Sign in'})).toBeTruthy();
});

it('refuses approval if the exact manifest changes between review and approval', async () => {
  const mutations: string[] = [];
  let seal = proof;
  vi.spyOn(globalThis,'fetch').mockImplementation(async (input,init) => {
    const url = String(input);
    if (init?.method === 'POST') { mutations.push(url); return json(null,204); }
    if (url.endsWith('/review')) return json({
      changes:[{path:'fixture.txt',before:{encoding:'utf-8',content:'before'},after:{encoding:'utf-8',content:'after'}}],
      reportDigest:proof,evidence:{ run,taskRevision:'source-1',diffDigest:proof,baseRevisions:{ fixture:'sha' } },
    });
    return json({ digest:seal, manifest:{workspace:first,task,run,taskRevision:'source-1',diffDigest:proof,reportDigest:proof,git:{repositoryKey:'fixture',baseCommit:'sha'}} });
  });
  const scope = createScope('synthetic',first,vi.fn(),new AbortController().signal);
  render(<DataScope scope={scope.scope}><CandidateReview path={path} task={task} run={run} revision="source-1"/></DataScope>);
  fireEvent.click(screen.getByRole('button',{name:'Load candidate and manifest'}));
  await screen.findByText('fixture.txt');
  fireEvent.click(screen.getByRole('checkbox'));
  seal = 'b'.repeat(64);
  fireEvent.click(screen.getByRole('button',{name:'Approve exact manifest'}));
  expect((await screen.findByRole('alert')).textContent).toContain('The exact manifest changed');
  expect(mutations).toEqual([]);
  expect((screen.getByRole('button',{name:'Publish approved draft'}) as HTMLButtonElement).disabled).toBe(true);
});

it('expires a verified session locally and removes workspace data without a second authentication request', async () => {
  history.replaceState(null,'','/console/user/'+first+'/tasks');
  const provider = oauth(1);
  const fetch = vi.spyOn(globalThis,'fetch').mockImplementation(async input => {
    const url = String(input);
    const oauthResult = provider(url);
    if (oauthResult) return oauthResult;
    if (url.endsWith('/membership')) return json({ workspace:first,principal:actor,role:0,status:1,revision:1 });
    return json([{ id:task, revision:'current', issue:{ title:'Expiring fixture task' } }]);
  });
  render(<App/>);
  fireEvent.click(screen.getByRole('button',{name:'Sign in'}));
  await screen.findByText('Expiring fixture task');
  await waitFor(() => expect(screen.getByRole('alert').textContent).toContain('Session expired'), { timeout:2_000 });
  expect(screen.queryByText('Expiring fixture task')).toBeNull();
  expect(screen.getByRole('button',{name:'Sign in'})).toBeTruthy();
  expect(fetch.mock.calls.filter(([url]) => String(url).endsWith('/token'))).toHaveLength(1);
});

it('reconciles the existing exact draft after an unavailable publication response without publishing again', async () => {
  const mutations: string[] = [];
  vi.spyOn(globalThis,'fetch').mockImplementation(async (input, init) => {
    const target = new URL(String(input), origin).pathname;
    if (init?.method === 'POST') {
      mutations.push(target);
      if (target.endsWith('/approve')) return json(null,204);
      if (target.endsWith('/publish')) return json({},503);
      return json({ state:'Published', evidence:'Existing draft receipt' });
    }
    if (target.endsWith('/review')) return json({
      changes:[{path:'fixture.txt',after:{encoding:'utf-8',content:'after'}}],
      reportDigest:proof,evidence:{ run,taskRevision:'source-1',diffDigest:proof,baseRevisions:{fixture:'sha'} },
    });
    return json({ digest:proof,manifest:{workspace:first,task,run,taskRevision:'source-1',
      diffDigest:proof,reportDigest:proof,git:{repositoryKey:'fixture',baseCommit:'sha'}} });
  });
  const scope = createScope('synthetic',first,vi.fn(),new AbortController().signal);
  render(<DataScope scope={scope.scope}><CandidateReview path={path} task={task} run={run} revision="source-1"/></DataScope>);
  fireEvent.click(screen.getByRole('button',{name:'Load candidate and manifest'}));
  await screen.findByText('fixture.txt');
  fireEvent.click(screen.getByRole('checkbox'));
  fireEvent.click(screen.getByRole('button',{name:'Approve exact manifest'}));
  await screen.findByText('Exact manifest approved. Publication is ready for a separate request.');
  fireEvent.click(screen.getByRole('button',{name:'Publish approved draft'}));
  fireEvent.click(within(screen.getByRole('dialog')).getByRole('button',{name:'Confirm'}));
  await screen.findByText(/Publication may be unresolved/);
  const recover = screen.getByLabelText('Previously claimed manifest digest') as HTMLInputElement;
  const retry = screen.getByRole('button',{name:'Check for existing draft'}) as HTMLButtonElement;
  expect(recover.value).toBe(proof);
  fireEvent.change(recover,{target:{value:'unknown'}});
  expect(retry.disabled).toBe(true);
  fireEvent.change(recover,{target:{value:proof}});
  fireEvent.submit(retry.closest('form')!);
  await screen.findByText('Existing draft receipt');
  expect((screen.getByRole('button',{name:'Publish approved draft'}) as HTMLButtonElement).disabled).toBe(true);
  const binding = path + '/candidate/publication/' + proof;
  expect(mutations).toEqual([binding+'/approve',binding+'/publish',binding+'/reconcile']);
});

it('discards pending membership history when focus revalidation withdraws workspace administration', async () => {
  history.replaceState(null,'','/console/admin/'+first+'/members');
  const provider = oauth();
  let role = 1;
  const oldHistory = pendingResponse();
  let historySignal: AbortSignal | null | undefined;
  const writes: string[] = [];
  vi.spyOn(globalThis,'fetch').mockImplementation(async (input, init) => {
    const url = new URL(String(input), origin);
    const login = provider(url.href);
    if (login) return login;
    if (init?.method === 'PUT' || init?.method === 'POST') writes.push(url.pathname);
    if (url.pathname.endsWith('/membership')) return json({ workspace:first, principal:actor, role, status:1, revision:role ? 1 : 2 });
    if (url.pathname.endsWith('/members')) return json([{ principal:other, role:0, status:1, revision:4 }]);
    if (url.pathname.endsWith('membership-history')) {
      historySignal = init?.signal;
      return oldHistory.promise;
    }
    return json({});
  });
  render(<App/>);
  fireEvent.click(screen.getByRole('button', {name:'Sign in'}));
  fireEvent.click(await screen.findByRole('button', {name:/Manage member/}));
  await waitFor(() => expect(historySignal).toBeTruthy());
  role = 0;
  fireEvent(window, new Event('focus'));
  await screen.findByRole('heading', {name:'Workspace administration denied'});
  expect(historySignal?.aborted).toBe(true);
  oldHistory.resolve(json([{ membership:{ principal:other, role:0, status:1, revision:4 }, note:'Previously authorized history' }]));
  await oldHistory.promise;
  expect(screen.queryByText('Previously authorized history')).toBeNull();
  expect(screen.queryByRole('button', {name:'Disable membership'})).toBeNull();
  expect(writes).toEqual([]);
});

it('checks current membership for each discovered workspace and drops withdrawn shortcuts', async () => {
  history.replaceState(null,'','/console/admin');
  const login = oauth();
  let withdrawn = false;
  let hidden = false;
  const membershipReads: string[] = [];
  vi.spyOn(document,'hidden','get').mockImplementation(() => hidden);
  vi.spyOn(globalThis,'fetch').mockImplementation(async input => {
    const url = new URL(String(input), origin);
    const provider = login(url.href);
    if (provider) return provider;
    if (url.pathname.endsWith('/session/workspaces')) return json({entries:[first,other].map(id => ({id,relation:'active',membershipRevision:1})), nextAfter:null, asOfUtc:'2026-12-08T00:00:00Z'});
    if (url.pathname.endsWith('/membership')) {
      const workspace = url.pathname.split('/')[4]!;
      membershipReads.push(workspace);
      return workspace === first && withdrawn ? json({},404) : json({ workspace,principal:actor,role:1,status:1,revision:1 });
    }
    return json([]);
  });
  render(<App/>);
  fireEvent.click(screen.getByRole('button',{name:'Sign in'}));
  fireEvent.click(await screen.findByRole('button',{name:first}));
  await screen.findByRole('heading',{name:'Workspace overview'});
  expect(screen.queryByLabelText('Workspace',{exact:true})).toBeNull();
  fireEvent.click(screen.getByRole('link',{name:'Switch workspace'}));
  fireEvent.click(await screen.findByRole('button',{name:other}));
  await screen.findByRole('heading',{name:'Workspace overview'});
  const picker = screen.getByLabelText('Workspace',{exact:true});
  hidden = true;
  fireEvent(window,new Event('focus'));
  expect(membershipReads).toEqual([first,other]);
  hidden = false;
  withdrawn = true;
  fireEvent.change(picker,{target:{value:first}});
  await screen.findByRole('heading',{name:'Workspace unavailable'});
  expect(screen.queryByLabelText('Workspace',{exact:true})).toBeNull();
  expect(screen.queryByRole('link',{name:'Members & access'})).toBeNull();
  withdrawn = false;
  fireEvent.click(screen.getByRole('button',{name:'Recheck membership'}));
  await screen.findByRole('heading',{name:'Workspace overview'});
  expect(membershipReads).toEqual([first,other,first,first]);
});

it('binds a workspace-only registration to its first verified principal and rejects a later principal substitution', async () => {
  history.replaceState(null,'','/console/admin/'+first+'/setup');
  const login = oauth(600,false);
  let principal = actor;
  const requests: string[] = [];
  vi.spyOn(globalThis,'fetch').mockImplementation(async input => {
    const url = new URL(String(input),origin);
    requests.push(url.pathname);
    const provider = login(url.href);
    if (url.pathname.endsWith('/registration')) return json({...await provider!.json(),scope:'workspace:read'});
    if (provider) return provider;
    if (url.pathname.endsWith('/membership')) return json({workspace:first,principal,role:1,status:1,revision:1});
    return json([]);
  });
  render(<App/>);
  fireEvent.click(screen.getByRole('button',{name:'Sign in'}));
  await screen.findByRole('heading',{name:'System settings'});
  fireEvent(window,new Event('focus'));
  await waitFor(() => expect(requests.filter(path => path.endsWith('/members'))).toHaveLength(2));
  principal = other;
  fireEvent(window,new Event('focus'));
  await screen.findByRole('heading',{name:'Workspace unavailable'});
  expect(requests).not.toContain('/api/v1/identity');
  expect(screen.queryByRole('heading',{name:'System settings'})).toBeNull();
});

it('shares a single in-flight revalidation and closes the admin surface on an unavailable authority service', async () => {
  history.replaceState(null,'','/console/admin/'+first+'/setup');
  const login = oauth();
  const outage = pendingResponse();
  let probes = 0;
  let membershipReads = 0;
  vi.spyOn(globalThis,'fetch').mockImplementation(async input => {
    const url = new URL(String(input),origin);
    const provider = login(url.href);
    if (provider) return provider;
    if (url.pathname.endsWith('/membership')) {
      membershipReads++;
      return json({workspace:first,principal:actor,role:1,status:1,revision:1});
    }
    if (url.pathname.endsWith('/members')) return ++probes === 1 ? json([]) : outage.promise;
    throw new Error('Unexpected management request');
  });
  render(<App/>);
  fireEvent.click(screen.getByRole('button',{name:'Sign in'}));
  await screen.findByRole('heading',{name:'System settings'});
  fireEvent(window,new Event('focus'));
  fireEvent(window,new Event('focus'));
  await waitFor(() => expect(probes).toBe(2));
  outage.resolve(json({},503));
  await screen.findByRole('heading',{name:'Workspace unavailable'});
  expect(screen.queryByRole('heading',{name:'System settings'})).toBeNull();
  expect(membershipReads).toBe(2);
});

it('returns to signed-out navigation after cancellation and restores the selected theme and compact navigation state', async () => {
  history.replaceState(null,'','/console/user');
  const registration = pendingResponse();
  vi.spyOn(globalThis,'fetch').mockReturnValue(registration.promise);
  render(<App/>);
  const navigation = screen.getByRole('button',{name:'Navigation'});
  fireEvent.click(navigation);
  expect(navigation.getAttribute('aria-expanded')).toBe('true');
  fireEvent.click(screen.getByRole('button',{name:'Dark theme'}));
  expect(document.documentElement.dataset.theme).toBe('dark');
  fireEvent.click(screen.getByRole('button',{name:'Light theme'}));
  expect(document.documentElement.dataset.theme).toBe('light');
  fireEvent.click(screen.getByRole('button',{name:'Sign in'}));
  fireEvent.click(await screen.findByRole('button',{name:'Cancel sign-in'}));
  registration.resolve(json({},503));
  expect(screen.queryByRole('button',{name:'Sign out'})).toBeNull();
  expect(screen.queryByRole('link',{name:'Admin mode'})).toBeNull();
});

it('enters installation administration with one canonical user session and no workspace membership', async () => {
  history.replaceState(null,'','/console/user');
  const provider = oauth();
  let authorized = true;
  const reads: string[] = [];
  vi.spyOn(globalThis,'fetch').mockImplementation(async input => {
    const url = new URL(String(input),origin);
    const auth = provider(url.href);
    if (auth) return auth;
    reads.push(url.pathname);
    if (url.pathname.endsWith('/capabilities')) return json({principal:actor,identityKind:'user',workspace:null,authorizationVersion:1,
      installationGrants:authorized ? [{scope:'installation',operation:'installation.observability.read',revision:'a'.repeat(64)}] : []});
    if (url.pathname.endsWith('/workspaces')) return json({entries:[],nextAfter:null,asOfUtc:'2026-12-09T00:00:00Z'});
    if (url.pathname === '/api/v1/platform/observability') return json({observedAtUtc:'2026-12-09T00:00:00Z',ready:true,measurement:null});
    throw new Error('Unexpected cross-scope read');
  });
  render(<App/>);
  fireEvent.click(screen.getByRole('button',{name:'Sign in'}));
  fireEvent.click(await screen.findByRole('link',{name:'Installation administration'}));
  await screen.findByText('No retained worker measurement.');
  expect(screen.queryByRole('region',{name:'Installation startup configuration'})).toBeNull();
  expect(screen.queryByRole('link',{name:'Members & access'})).toBeNull();
  expect(reads.some(path => path.includes('/workspaces/'))).toBe(false);
  authorized = false;
  fireEvent(window,new Event('focus'));
  await waitFor(() => expect(screen.queryByRole('region',{name:'Installation health'})).toBeNull());
  expect(screen.getByRole('button',{name:'Open workspace'})).toBeTruthy();
  expect(screen.getByRole('button',{name:'Sign out'})).toBeTruthy();
});
