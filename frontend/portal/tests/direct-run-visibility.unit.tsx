// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1:44777/"}
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import Engineer from '../src/pages/engineer';
import { createScope, DataScope } from '../src/session';

const actor = '10000000-0000-0000-0000-000000000001';
const workspace = '10000000-0000-0000-0000-000000000002';
const run = '10000000-0000-0000-0000-000000000003';
const task = '10000000-0000-0000-0000-000000000004';
const root = '/api/v1/workspaces/' + workspace;
const result = {id:run,task,requester:actor,revision:'revision-1',mode:'Build',state:'Completed'};
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

function show(page: string) {
  const {scope} = createScope('fixture',workspace,()=>{},new AbortController().signal);
  const fetch = vi.spyOn(globalThis,'fetch').mockImplementation(async input => {
    const url = new URL(String(input),location.origin);
    if(url.pathname===root+'/engineering-features') return Response.json({workSources:false,telemetry:false});
    if(url.pathname===root+'/runs') return Response.json([result]);
    if(url.pathname===root+'/questions') return Response.json([]);
    if(url.pathname===root+'/activity/self') return Response.json({modes:[]});
    if(url.pathname===root+'/balance') return Response.json({balance:{availableUsd:0}});
    return new Response(null,{status:404});
  });
  render(<DataScope scope={scope}><Engineer route={{mode:'user',workspace,page,args:[]}} principal={actor}/></DataScope>);
  return fetch;
}

it('shows the direct run in overview without calling a disabled work-source route', async () => {
  const fetch = show('overview');
  expect(await screen.findByRole('link',{name:/Build/})).toBeTruthy();
  expect(await screen.findByText('Work-source integration is disabled for this installation.')).toBeTruthy();
  expect(fetch.mock.calls.some(([url])=>String(url).includes('/backlog?'))).toBe(false);
});

it('lists the direct run while showing UTC search as disabled', async () => {
  const fetch = show('runs');
  expect(await screen.findByRole('link',{name:/Inspect run/})).toBeTruthy();
  expect(await screen.findByText('UTC run search is disabled because telemetry is off for this installation.')).toBeTruthy();
  expect(fetch.mock.calls.some(([url])=>String(url).includes('/observability/runs'))).toBe(false);
});

it('keeps balance and activity available without calling disabled financial telemetry', async () => {
  const fetch = show('usage');
  expect(await screen.findByText('Operational telemetry is disabled for this installation.')).toBeTruthy();
  expect(await screen.findByText(/Authoritative activity projection/)).toBeTruthy();
  expect(fetch.mock.calls.some(([url])=>String(url).endsWith('/balance'))).toBe(true);
  expect(fetch.mock.calls.some(([url])=>String(url).includes('/observability/self-financial'))).toBe(false);
});
