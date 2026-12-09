import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { allocationPage, InstallationFundingAllocations } from '../src/pages/funding-allocations';
import { createScope, DataScope } from '../src/session';

const actor = '10000000-0000-4000-8000-000000000001';
const first = '10000000-0000-4000-8000-000000000002';
const second = '10000000-0000-4000-8000-000000000003';
const item = { workspace: first, ceiling: '70', consumed: '25', held: '20' };
const page = { schemaVersion: 1, resource: 'metered', currency: 'USD', ceiling: '100', version: 2,
  asOfUtc: '2026-01-01T00:00:00Z', eligibleWorkspaces: [first, second],
  allocations: [item, { ...item, workspace: second, ceiling: '20', consumed: '0', held: '0' }], latest: null };

beforeEach(() => {
  HTMLDialogElement.prototype.showModal = function () { this.open = true; };
  HTMLDialogElement.prototype.close = function () { this.open = false; };
});
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('rejects allocation responses from another funding unit or workspace', () => {
  for (const change of [{ resource: 'prepaid' }, { currency: 'EUR' }, { schemaVersion: 2 }, { version: -1 },
    { asOfUtc: null }, { ceiling: 'unknown' }, { eligibleWorkspaces: [first, first] }, { eligibleWorkspaces: [first] },
    { allocations: [{ ...item, held: -1 }] }, { allocations: [item, item] }])
    expect(() => allocationPage({ ...page, ...change }, 'metered')).toThrow();
});

it('transfers exact approved USD allocation capacity and checks the returned operation', async () => {
  const changes: Record<string, unknown>[] = [];
  const request = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    expect(new URL(String(input)).pathname).toBe('/api/v1/configuration/installation/funding/metered');
    if (!init?.body) return Response.json(page);
    const body = JSON.parse(String(init.body));
    changes.push(body);
    return Response.json({ operation: body.operation, actor, action: 'transfer', version: 3, sourceVersion: null,
      effects: [{ workspace: first, before: '70', after: '65.25' }, { workspace: second, before: '20', after: '24.75' }] });
  });
  const { scope } = createScope('funding-fixture', '', () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><InstallationFundingAllocations manage actor={actor}/></DataScope>);
  fireEvent.change(await screen.findByLabelText('Allocation action'), { target: { value: 'transfer' } });
  fireEvent.change(screen.getByLabelText('Source workspace'), { target: { value: first } });
  fireEvent.change(screen.getByLabelText('Destination workspace'), { target: { value: second } });
  fireEvent.change(screen.getByLabelText('Amount in USD'), { target: { value: '4.750000' } });
  fireEvent.click(screen.getByRole('button', { name: 'Apply funding allocation' }));
  fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Confirm' }));
  await waitFor(() => expect(changes).toMatchObject([{ action: 'transfer', from: first, to: second, amount: '4.750000', expectedVersion: 2 }]));
  expect(request).toHaveBeenCalled();
});

it('rejects a substituted allocation receipt', async () => {
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (_input, init) => init?.body
    ? Response.json({ ...JSON.parse(String(init.body)), actor: first, sourceVersion: null,
      effects: [{ workspace: second, before: '20', after: '23' }] })
    : Response.json({ ...page, allocations: [item] }));
  const { scope } = createScope('funding-reject-fixture', '', () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><InstallationFundingAllocations manage actor={actor}/></DataScope>);
  fireEvent.change(await screen.findByLabelText('Destination workspace'), { target: { value: second } });
  fireEvent.change(screen.getByLabelText('Amount in USD'), { target: { value: '3' } });
  fireEvent.click(screen.getByRole('button', { name: 'Apply funding allocation' }));
  fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Confirm' }));
  await screen.findByText('Funding allocation could not be verified.');
});

it('retries an unconfirmed reversal with the exact operation and version', async () => {
  const post: unknown[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (_input, init) => {
    if (!init?.body) return Response.json({ ...page, latest: { action: 'transfer', version: 2,
      effects: [{ workspace: first, before: '75', after: '70' }, { workspace: second, before: '15', after: '20' }] } });
    const body = JSON.parse(String(init.body));
    post.push(body);
    if (post.length === 1) return new Response(null, { status: 503 });
    return Response.json({ operation: body.operation, actor, action: 'reverse', version: 3, sourceVersion: 2,
      effects: [{ workspace: first, before: '70', after: '75' }, { workspace: second, before: '20', after: '15' }] });
  });
  const { scope } = createScope('funding-reverse-fixture', '', () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><InstallationFundingAllocations manage actor={actor}/></DataScope>);
  fireEvent.change(await screen.findByLabelText('Allocation action'), { target: { value: 'reverse' } });
  async function confirm() {
    const apply = await screen.findByRole('button', { name: 'Apply funding allocation' });
    await waitFor(() => expect((apply as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(apply);
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Confirm' }));
  }
  await confirm();
  await waitFor(() => expect(post).toHaveLength(1));
  await confirm();
  await waitFor(() => expect(post).toHaveLength(2));
  expect(post[1]).toEqual(post[0]);
  expect(post[0]).toMatchObject({ action: 'reverse', sourceVersion: 2, expectedVersion: 2 });
});

it('changes instrument without presenting mutation controls to a reader', async () => {
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input) =>
    Response.json({ ...page, resource: new URL(String(input)).pathname.split('/').at(-1) }));
  const { scope } = createScope('funding-reader-fixture', '', () => {}, new AbortController().signal);
  render(<DataScope scope={scope}><InstallationFundingAllocations manage={false} actor={actor}/></DataScope>);
  await screen.findByRole('table', { name: 'Current workspace allocations in USD' });
  fireEvent.change(screen.getByLabelText('Funding instrument'), { target: { value: 'prepaid' } });
  await screen.findByRole('table', { name: 'Current workspace allocations in USD' });
  expect(screen.queryByLabelText('Allocation action')).toBeNull();
});
