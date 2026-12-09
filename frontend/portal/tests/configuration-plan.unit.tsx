import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { createScope, DataScope } from '../src/session';
import { ConfigurationPlan, decodePlan, providersInput } from '../src/pages/configuration-plan';
import { installationGrants } from '../src/pages/installation';
import { pendingResponse } from './pending-response';

const current = { owner:'deployment',revision:'a'.repeat(64),admissionEnabled:true,dispatchEnabled:false,publicationEnabled:true,disabledProviders:['a','b'],restartRequired:true } as const;
const initial = {...current,disabledProviders:[...current.disabledProviders]};
const submitted = {admissionEnabled:true,dispatchEnabled:true,publicationEnabled:true,disabledProviders:['b','a']};
const proposed = {...initial,...submitted,revision:'b'.repeat(64)};
const plan = {version:1,owner:'deployment',current:initial,proposed,changedFields:['dispatchEnabled'],requiresRestart:true};
const principal = '00000000-0000-0000-0000-000000000001';
const reply = (x:unknown,status=200) => new Response(JSON.stringify(x),{status});
const submit = () => screen.getByRole('button',{name:'Preview changes'});
afterEach(() => {cleanup();vi.restoreAllMocks();});

function fixture(fetch: typeof globalThis.fetch) {
  vi.spyOn(globalThis,'fetch').mockImplementation(fetch);
  const life = new AbortController();
  const boundary = createScope('preview-only','',vi.fn(),life.signal);
  const view = render(<DataScope scope={boundary.scope}><ConfigurationPlan current={initial}/></DataScope>);
  return {view,life};
}
it('posts the typed preview only and clears an outdated result when edited', async () => {
  const calls: string[] = [];
  fixture(async (input,init) => {
    calls.push(new URL(String(input)).pathname);
    expect(init?.method).toBe('POST');
    expect(JSON.parse(String(init?.body))).toEqual({version:1,expectedRevision:initial.revision,proposed:{...submitted,disabledProviders:['a','b']}});
    return reply(plan);
  });
  fireEvent.click(screen.getByLabelText('Dispatch')); fireEvent.click(submit()); await screen.findByText('Changes requiring restart');
  expect(screen.getByText(proposed.revision)).toBeTruthy();
  fireEvent.change(screen.getByLabelText('Disabled provider IDs (comma-separated)'),{target:{value:'private path /'}});
  expect(screen.queryByText(proposed.revision)).toBeNull();
  expect((submit() as HTMLButtonElement).disabled).toBe(true);
  expect(calls).toEqual(['/api/v1/platform/configuration/plan']);
});
it('shows a verified no-change preview without suggesting a restart', async () => {
  fixture(async () => reply({...plan,proposed:initial,changedFields:[],requiresRestart:false}));
  fireEvent.click(submit()); await screen.findByText('No configuration changes.');
  expect(screen.queryByText('Changes requiring restart')).toBeNull();
});
it.each([400,401,403,409,503])('keeps refused or stale previews out of the result for %i', async status => {
  fixture(async () => reply({},status));
  fireEvent.click(submit()); await screen.findByRole('alert'); expect(screen.queryByText(initial.revision)).toBeNull();
});
it('discards a delayed approved preview on authority withdrawal', async () => {
  const pending = pendingResponse(); let request:AbortSignal | undefined | null;
  const {view,life} = fixture(async (_input,init) => {request=init?.signal; return pending.promise;});
  fireEvent.click(submit()); await waitFor(() => expect(request).toBeTruthy());
  life.abort(); view.unmount(); pending.resolve(reply({...plan,proposed:initial,changedFields:[],requiresRestart:false}));
  expect(request?.aborted).toBe(true); expect(screen.queryByText(initial.revision)).toBeNull();
});
it('requires a separate read grant to expose the planning capability', () => {
  const grant = (operation:string) => ({operation,scope:'installation',revision:initial.revision});
  const caps = {principal,identityKind:'user',authorizationVersion:1,workspace:null,installationGrants:[grant('installation.configuration.plan')]};
  expect(installationGrants(caps,principal).size).toBe(0);
  expect(installationGrants({...caps,installationGrants:[...caps.installationGrants,grant('installation.configuration.read')]},principal).size).toBe(2);
});
it.each([ {version:2},{owner:'operator'},{current:{...initial,revision:proposed.revision}},{current:{...initial,publicationEnabled:false}},
  {proposed:{...proposed,admissionEnabled:false}},{proposed:{...proposed,disabledProviders:['different']}},{changedFields:{}},{changedFields:[]},
  {changedFields:['publicationEnabled']},{requiresRestart:false},{proposed:{...proposed,revision:initial.revision}} ])('refuses an unbound or inconsistent preview %#', patch => {
  expect(() => decodePlan({...plan,...patch},initial,submitted)).toThrow();
});
it.each(['dup,dup','a,,b','with space','invalid!','a'.repeat(129),Array.from({length:129},(_,i)=>String(i)).join(','),
  Array.from({length:40},(_,i)=>'a'.repeat(126)+i).join(',')])('rejects an invalid provider set %#', raw => expect(providersInput(raw)).toBeNull());
it('accepts case-sensitive and empty disable lists', () => {
  expect(providersInput('vendor:region/default, _legacy')).toEqual(['vendor:region/default','_legacy']);
  expect(providersInput('_bad/namespace')).toBeNull();
  expect(providersInput(' ')).toEqual([]); expect(providersInput('x, X, local.test-1_a')).toEqual(['x','X','local.test-1_a']);
});
