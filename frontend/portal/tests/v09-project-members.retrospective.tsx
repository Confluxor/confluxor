import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { ProjectSettings } from '../src/pages/project-settings';
import { createScope, DataScope } from '../src/session';

const workspace = '00000000-0000-0000-0000-000000000001';
const project = '00000000-0000-0000-0000-000000000002';
const existing = 'ef500000-0000-0000-0000-000000000003';
const newcomer = 'ab400000-0000-0000-0000-000000000004';
const another = 'cd600000-0000-0000-0000-000000000005';
const path = `/api/v1/workspaces/${workspace}/projects/${project}`;
const membersPath = path + '/members';
const operation = expect.stringMatching(/^[0-9a-f-]{36}$/);

type Member = { principal: string; revision: number; active: boolean };
type Change = { principal: string; expectedRevision: number; active: boolean; operation: string };

HTMLDialogElement.prototype.showModal = function () { this.open = true; };
HTMLDialogElement.prototype.close = function () { this.open = false; };
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

function openSettings(initial: Member[], respond?: (receipt: Member, sends: number) => Member) {
  const members = new Map(initial.map(row => [row.principal, row]));
  const receipts = new Map<string, Member>();
  const attempts: Change[] = [];
  const requests: Array<{ method: string; pathname: string; search: string; authorization: string | null }> = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const { origin, pathname, search } = new URL(String(input));
    const method = init?.method ?? 'GET';
    const authorization = new Headers(init?.headers).get('Authorization');
    requests.push({ method, pathname, search, authorization });
    if (authorization !== 'Bearer fixture' || origin !== 'https://console.test') return new Response(null, { status: 401 });
    if (method === 'GET' && pathname === membersPath && search === '?limit=50')
      return Response.json({ members: [...members.values()].sort((left, right) => left.principal.localeCompare(right.principal)), after: null });
    if (method === 'GET' && pathname === path + '/profiles') return Response.json({ profiles: [], after: null });
    if (method !== 'POST' || pathname !== membersPath || search !== '') return new Response(null, { status: 405 });
    const change = JSON.parse(String(init?.body)) as Change;
    attempts.push(change);
    const previous = receipts.get(change.operation);
    if (previous) return Response.json(respond?.(previous, attempts.length) ?? previous);
    if ((members.get(change.principal)?.revision ?? 0) !== change.expectedRevision) return new Response(null, { status: 409 });
    const next = { principal: change.principal, revision: change.expectedRevision + 1, active: change.active };
    members.set(next.principal, next);
    receipts.set(change.operation, next);
    return Response.json(respond?.(next, attempts.length) ?? next);
  });
  const { scope } = createScope('fixture', workspace, () => {}, new AbortController().signal);
  const validName = (value: unknown): value is string => typeof value === 'string' && value.length > 0;
  render(<DataScope scope={scope}><ProjectSettings path={path} name="Shared fixture" shared administrator validName={validName}/></DataScope>);
  return { attempts, requests, receipts };
}

function openConfirmation(label: string) {
  fireEvent.click(screen.getByRole('button', { name: label }));
  return within(screen.getByRole('dialog', { name: label }));
}

function confirm(label: string) {
  fireEvent.click(openConfirmation(label).getByRole('button', { name: 'Confirm' }));
}

function memberTable() {
  return within(screen.getByRole('table', { name: 'Project members' }));
}

function memberRow(principal: string) {
  return within(memberTable().getByRole('row', { name: new RegExp(principal, 'i') }));
}

it('sends an exact new grant at revision zero and prevents a duplicate add after receipt', async () => {
  const fixture = openSettings([{ principal: existing, revision: 5, active: true }]);
  const input = await screen.findByLabelText('Workspace member ID');
  fireEvent.change(input, { target: { value: newcomer.toUpperCase() } });
  const dialog = openConfirmation('Add project member');
  expect(dialog.getByText(new RegExp(newcomer, 'i'))).toBeTruthy();
  expect(fixture.attempts).toEqual([]);
  fireEvent.click(dialog.getByRole('button', { name: 'Confirm' }));
  await screen.findByText(`Project access granted for ${newcomer}.`);
  expect(memberRow(newcomer).getByRole('cell', { name: '1' })).toBeTruthy();
  expect(memberRow(newcomer).getByRole('cell', { name: 'Active' })).toBeTruthy();
  expect((input as HTMLInputElement).value).toBe('');

  fireEvent.change(input, { target: { value: newcomer } });
  expect(screen.getByText('Use the access action for this existing project member.')).toBeTruthy();
  expect((screen.getByRole('button', { name: 'Add project member' }) as HTMLButtonElement).disabled).toBe(true);
  expect(fixture.attempts).toEqual([{ principal: newcomer, expectedRevision: 0, active: true, operation }]);
  expect(fixture.requests.filter(request => request.method === 'POST')).toEqual([
    { method: 'POST', pathname: membersPath, search: '', authorization: 'Bearer fixture' },
  ]);
});

it('revokes one selected member and grants them again only at the new exact revision', async () => {
  const fixture = openSettings([{ principal: existing, revision: 5, active: true },
    { principal: another, revision: 8, active: true }]);
  await screen.findByRole('row', { name: new RegExp(existing, 'i') });
  fireEvent.click(memberRow(existing).getByRole('button', { name: 'Revoke access' }));
  const revoke = within(screen.getByRole('dialog', { name: 'Revoke access' }));
  expect(revoke.getByText(`Revoke access for workspace member ${existing} at revision 5.`)).toBeTruthy();
  fireEvent.click(revoke.getByRole('button', { name: 'Confirm' }));
  await screen.findByText(`Project access revoked for ${existing}.`);
  expect(memberRow(existing).getByRole('cell', { name: '6' })).toBeTruthy();
  expect(memberRow(existing).getByRole('cell', { name: 'Inactive' })).toBeTruthy();
  expect(memberRow(another).getByRole('cell', { name: '8' })).toBeTruthy();
  expect(memberRow(another).getByRole('cell', { name: 'Active' })).toBeTruthy();

  confirm('Grant access');
  await screen.findByText(`Project access granted for ${existing}.`);
  expect(memberRow(existing).getByRole('cell', { name: '7' })).toBeTruthy();
  expect(fixture.attempts).toEqual([
    { principal: existing, expectedRevision: 5, active: false, operation },
    { principal: existing, expectedRevision: 6, active: true, operation },
  ]);
  expect(fixture.attempts[0]?.operation).not.toBe(fixture.attempts[1]?.operation);
  expect(fixture.receipts.size).toBe(2);
});

it('withholds success for a foreign member or wrong revision and accepts the exact replay once', async () => {
  const fixture = openSettings([{ principal: existing, revision: 5, active: true }], (receipt, sends) =>
    sends === 1 ? { ...receipt, principal: another } :
      sends === 2 ? { ...receipt, revision: receipt.revision + 1 } : receipt);
  await screen.findByRole('row', { name: new RegExp(existing, 'i') });
  for (let expected = 1; expected <= 2; expected++) {
    confirm('Revoke access');
    await screen.findByText('The project member receipt did not match the requested change.');
    expect(screen.queryByText(`Project access revoked for ${existing}.`)).toBeNull();
    expect(memberRow(existing).getByRole('cell', { name: '5' })).toBeTruthy();
    expect(fixture.attempts).toHaveLength(expected);
  }
  confirm('Revoke access');
  await screen.findByText(`Project access revoked for ${existing}.`);
  expect(memberRow(existing).getByRole('cell', { name: '6' })).toBeTruthy();
  expect(memberRow(existing).getByRole('cell', { name: 'Inactive' })).toBeTruthy();
  expect(fixture.attempts).toHaveLength(3);
  expect(fixture.attempts[0]).toEqual({ principal: existing, expectedRevision: 5, active: false, operation });
  expect(fixture.attempts[1]).toEqual(fixture.attempts[0]);
  expect(fixture.attempts[2]).toEqual(fixture.attempts[0]);
  expect(fixture.receipts.size).toBe(1);
});
