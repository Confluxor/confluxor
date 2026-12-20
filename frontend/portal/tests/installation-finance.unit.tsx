import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { financePage } from '../src/pages/installation-finance';
import { InstallationAdministration, useInstallation } from '../src/pages/installation';
import { pendingResponse } from './pending-response';

const first='10000000-0000-0000-0000-000000000001', second='20000000-0000-0000-0000-000000000002';
const stamp='2026-12-09T10:05:31.0000000+00:00';
const account={id:first,resource:'MonetarySpend',currency:'USD',quotaWindow:null,ceiling:'98765432109876543210.12500',consumed:'0.0000000000000000000000000001',
  reserved:'0.00',startsAt:stamp,endsAt:"2026-12-10T00:00:00Z"};
const page={accounts:[account],nextAfter:null,observedAtUtc:stamp};
const reply=(data:unknown,status=200) => new Response(JSON.stringify(data),{status});
afterEach(() => { cleanup(); vi.restoreAllMocks(); });
it.each([null,{...page,observedAtUtc:'tomorrow'},{...page,observedAtUtc:'2026-12-09T12:00:00+02:00'}, {...page,accounts:null},
  {...page,accounts:Array(51).fill(account)}, {...page,accounts:[account,account]}, {...page,accounts:[],nextAfter:first},
  {...page,nextAfter:second}])('rejects unverified timestamps, cursors and duplicate account pages %#', data => {
  expect(() => financePage(data)).toThrow();
});
it.each([{id:'bad'},{resource:'Other'},{resource:4},{currency:'usd'},{currency:0},{quotaWindow:' '},{quotaWindow:false},{ceiling:123},{consumed:'NaN'},
  {reserved:'-1'},{startsAt:'not UTC'},{endsAt:123},{startsAt:null},{currency:null},{quotaWindow:'stray window'}])('rejects an invalid financial account field %#', bad => {
  expect(() => financePage({...page,accounts:[{...account,...bad}]})).toThrow();
});
it('preserves decimal strings, dimensions and nulls without disclosing extra tenant fields', () => {
  const local={...account,id:second,resource:'SubscriptionPercent',currency:null,quotaWindow:'operator-window',startsAt:null,endsAt:null};
  expect(financePage({...page,accounts:[{...local,workspace:'private',credential:'private'}]},first).accounts).toEqual([local]);
  expect(() => financePage(page,second)).toThrow();
});
function fixture(handler:(url:URL,init?:RequestInit)=>Promise<Response>, finance=true) {
  const session={canReadIdentity:true,principal:first,secret:'fixture-finance',life:new AbortController()};
  const calls:string[]=[];
  let granted=finance;
  vi.spyOn(globalThis,'fetch').mockImplementation(async (input,init) => {
    const url=new URL(String(input)); calls.push(url.pathname+url.search);
    if (url.pathname.endsWith('/capabilities')) return reply({principal:first,identityKind:'user',authorizationVersion:1,workspace:null,
      installationGrants:[{operation:granted?'installation.finance.read':'installation.configuration.read',scope:'installation',revision:'b'.repeat(64)}]});
    return handler(url,init);
  });
  function Page() {const access=useInstallation(session); return access ? <InstallationAdministration access={access}/> : null;}
  render(<Page/>);
  return {calls,revoke:() => {granted=false;fireEvent(window,new Event('focus'));}};
}
it('paginates by the exact last identity and displays each amount with its unit', async () => {
  let empty=false;
  const {calls}=fixture(async url => reply(empty ? {...page,accounts:[]} : url.searchParams.has('after')
    ? {...page,accounts:[{...account,id:second,currency:null,resource:'UsageCredits'}]} : {...page,nextAfter:first}));
  await screen.findByText(account.ceiling); await screen.findByText(account.consumed); await screen.findByText('USD');
  fireEvent.click(screen.getByRole('button',{name:'More accounts'})); await screen.findByText('UsageCredits');
  expect(calls.at(-1)).toBe('/api/v1/platform/finance?limit=50&after='+first);
  fireEvent.click(screen.getByRole('button',{name:'Previous accounts'})); await screen.findByText('USD');
  empty=true; fireEvent.click(screen.getByRole('button',{name:'Refresh financial accounts'}));
  await screen.findByText('No global accounts observed on this page.');
  expect(screen.queryByText(account.ceiling)).toBeNull();
});
it('never fetches financial accounts for a configuration grant', async () => {
  const {calls}=fixture(async () => reply({},503),false);
  await screen.findByRole('alert'); expect(calls.some(path => path.includes('finance'))).toBe(false);
});
it('reads personal capacity only on request and displays reported and assumed amounts separately', async () => {
  const personal='/api/v1/platform/finance/personal-capacity';
  const {calls}=fixture(async url => url.pathname===personal ? reply({version:1,hasMore:false,accounts:[
    {scope:'Global',provider:null,resource:'OutputTokens',capacity:32768,confirmedConsumed:1000,assumedCeilingExposure:2048,
      effectiveCommitted:3048,reserved:50622,unknownActualUsageCount:3,credential:'private fixture'},
  ],configuredOutputOverlay:{provider:'fixture',originalOutputTokens:32768,configuredOutputTokens:230891,maximumResponseTokens:45056}}) : reply(page));
  const read=await screen.findByRole('button',{name:'Read personal Build capacity'});
  expect(calls).not.toContain(personal);
  fireEvent.click(read);
  await screen.findByRole('table',{name:'Personal Build capacity accounts'});
  expect(screen.getByRole('columnheader',{name:'Attempts with unknown usage'})).toBeTruthy();
  for (const amount of ['1000','2048','3048','50622','3','230891','45056'])
    expect(screen.getByRole('cell',{name:amount})).toBeTruthy();
  expect(screen.queryByText('private fixture')).toBeNull();
  expect(calls).toContain(personal);
});
it.each([401,403,404])('hides the financial projection on a scoped %i', async status => {
  const {calls}=fixture(async () => reply({},status));
  await waitFor(() => expect(calls.some(path=>path.includes('finance'))).toBe(true));
  await waitFor(() => expect(screen.queryByRole('region',{name:'Global financial accounts'})).toBeNull());
});
it('keeps an outage distinct from a verified empty account page', async () => {
  fixture(async () => reply({},503)); await screen.findByRole('alert'); expect(screen.queryByText('No global accounts observed on this page.')).toBeNull();
});
it('cancels financial evidence while a different grant is being revalidated', async () => {
  const pending=pendingResponse(); let signal:AbortSignal | undefined | null;
  const {revoke}=fixture(async (url,init) => {
    if (!url.pathname.endsWith('/finance')) return reply({},403);
    signal=init?.signal; return pending.promise;
  });
  await waitFor(() => expect(signal).toBeTruthy()); revoke(); expect(signal?.aborted).toBe(true);
  await act(async () => {pending.resolve(reply(page));await pending.promise;});
  expect(screen.queryByText(account.ceiling)).toBeNull();
});
