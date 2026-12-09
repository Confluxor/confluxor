import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { PersonalSetup, setupName, setupResult, setupStatus } from '../src/pages/personal-setup';
import * as auth from '../src/auth';
import { pendingResponse } from './pending-response';

const owner = '00000000-0000-0000-0000-000000000001';
const workspace = '00000000-0000-0000-0000-000000000002';
const receipt = '00000000-0000-0000-0000-000000000003';
const unclaimed = { state:'unclaimed', revision:0, owner };
const claimed = { state:'claimed', revision:1, owner, personalWorkspace:workspace, readinessReceipt:receipt };
const complete = { state:'claimed', revision:1, owner, workspace, receipt };
const json = (data: unknown, status = 200) => new Response(JSON.stringify(data),{ status });
const check = () => screen.getByRole('button',{name:'Verify owner and check setup'});
const create = () => screen.getByRole('button',{name:'Verify owner and create workspace'});
const name = () => screen.getByLabelText('Personal workspace name');
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

function fixture(fetch: typeof globalThis.fetch) {
  const life = new AbortController(), open = vi.fn();
  const sign = vi.spyOn(auth,'signIn').mockResolvedValue({secret:'owner-only',expires:null,canReadIdentity:false});
  const network = vi.spyOn(globalThis,'fetch').mockImplementation((input,init) => {
    if (input === '/console/owner-registration') {
      expect(new Headers(init?.headers).has('Authorization')).toBe(false);
      return Promise.resolve(json({scope:'installation:bootstrap',authenticationContext:'owner'}));
    }
    expect(new Headers(init?.headers).get('Authorization')).toBe('Bearer owner-only');
    return fetch(input,init);
  });
  const ui = render(<PersonalSetup principal={owner} lifetime={life.signal} open={open}/>);
  return {ui,life,open,sign,network};
}
async function ready() { fireEvent.click(await screen.findByRole('button',{name:'Verify owner and check setup'})); }
async function enter() {
  await ready();
  fireEvent.change(await screen.findByLabelText('Personal workspace name'),{target:{value:'  Cafe\u0301  '}});
}

it('rechecks the same owner and unclaimed revision before one normalized write and shows the actual receipt', async () => {
  const requests: string[] = [];
  const {open,sign} = fixture(async (input, init) => {
    const path = new URL(String(input)).pathname;
    requests.push(path);
    if (path.endsWith('/status')) return json(unclaimed);
    expect(path).toBe('/api/v1/bootstrap/personal-workspace');
    expect(JSON.parse(String(init?.body))).toEqual({operation:expect.stringMatching(/^[\da-f-]{36}$/), expectedOwner:owner,expectedRevision:0,displayName:'Café'});
    return json(complete);
  });
  await enter(); fireEvent.click(create()); fireEvent.click(create());
  expect(await screen.findByText(receipt)).toBeTruthy();
  fireEvent.click(screen.getByRole('button',{name:'Open personal workspace'}));
  expect(open).toHaveBeenCalledWith(workspace);
  expect(requests).toEqual(['/api/v1/bootstrap/status','/api/v1/bootstrap/status','/api/v1/bootstrap/personal-workspace']);
  expect(sign.mock.calls.map(call => call[1])).toEqual(['bootstrap','bootstrap']);
});
it.each([ [{ ...unclaimed, owner:workspace },'same account'], [{},'same account'], [{...unclaimed,revision:1},'could not be verified'], [null,'Invalid response'] ])('refuses a stale or mismatched owner on recheck %#', async (bad,message) => {
  let reads = 0;
  fixture(async (_input,init) => {
    expect(init?.method).toBeUndefined(); return json(++reads === 1 ? unclaimed : bad);
  });
  await enter(); fireEvent.click(create());
  expect((await screen.findByRole('alert')).textContent).toContain(message);
  expect(screen.queryByLabelText('Personal workspace name')).toBeNull();
});
it.each([ { data:claimed, expected:receipt }, {data:{ state:'existing',owner,revision:1 },expected:'This installation already has workspaces.'} ])('reconciles a claim made by another client before the POST %#', async ({data,expected}) => {
  let reads = 0;
  fixture(async (_input,init) => { expect(init?.method).toBeUndefined(); return json(++reads === 1 ? unclaimed : data); });
  await enter(); fireEvent.click(create());
  expect(await screen.findByText(expected,{exact:false})).toBeTruthy();
  expect(screen.queryByLabelText('Personal workspace name')).toBeNull();
});
it('retains the exact operation and payload through an uncertain write and revalidates before replay', async () => {
  const writes: string[] = [];
  fixture(async (input,init) => {
    if (String(input).endsWith('/status')) return json(unclaimed);
    writes.push(String(init?.body));
    return writes.length === 1 ? json({},503) : json(complete);
  });
  await enter(); fireEvent.click(create()); await screen.findByRole('alert'); fireEvent.click(check());
  await screen.findByLabelText('Personal workspace name'); expect((name() as HTMLInputElement).disabled).toBe(true);
  fireEvent.click(create()); await screen.findByText(receipt); expect(writes).toHaveLength(2); expect(writes[0]).toBe(writes[1]);
});
it('withdraws the form when fresh authorization fails before submit', async () => {
  const { sign } = fixture(async () => json(unclaimed));
  await enter();
  sign.mockRejectedValueOnce(new Error('Owner sign-in refused')); fireEvent.click(create());
  expect((await screen.findByRole('alert')).textContent).toBe('Owner sign-in refused');
  expect(screen.queryByLabelText('Personal workspace name')).toBeNull();
});
it('discards a delayed status reply after the ordinary session ends', async () => {
  const pending = pendingResponse();
  const {life,network} = fixture(async () => pending.promise);
  await ready(); await waitFor(() => expect(network).toHaveBeenCalledTimes(2)); life.abort();
  pending.resolve(json(unclaimed)); await waitFor(() => expect(network.mock.calls[1]![1]!.signal!.aborted).toBe(true));
  expect(screen.queryByLabelText('Personal workspace name')).toBeNull();
});
it('hides unconfigured owner registration without opening a popup', async () => {
  const network = vi.spyOn(globalThis,'fetch').mockResolvedValue(json({},404));
  render(<PersonalSetup principal={owner} lifetime={new AbortController().signal} open={vi.fn()}/>);
  await waitFor(() => expect(network).toHaveBeenCalledOnce());
  expect(screen.queryByRole('heading',{name:'Personal installation setup'})).toBeNull();
});
it('requires exact claimed pointers, revisions and owner when decoding status and receipts', () => {
  for (const invalid of [{...claimed,personalWorkspace:null},{...claimed,readinessReceipt:undefined},{...unclaimed,personalWorkspace:workspace},{...unclaimed,readinessReceipt:receipt},{state:'existing',revision:0,owner}])
    expect(() => setupStatus(invalid,owner)).toThrow();
  for (const invalid of [{...complete,state:'unclaimed'},{...complete,revision:0},{...complete,owner:workspace},{...complete,workspace:'bad'},{...complete,receipt:null}])
    expect(() => setupResult(invalid,owner)).toThrow();
});
it.each(['','  ','a'.repeat(129),'a\nb','\u200Dz','a\u2028b','a\u2029b'])('rejects invalid workspace display name %#', raw => expect(setupName(raw)).toBeNull());
