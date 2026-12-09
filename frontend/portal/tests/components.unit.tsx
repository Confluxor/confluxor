import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { DateWindow } from '../src/pages/data';
import { StageGraph } from '../src/pages/execution';
import { Series, Table, Value } from '../src/ui';

afterEach(cleanup);
it('period controls validate calendar range before invoking the parent', () => {
  const change = vi.fn();
  render(<DateWindow initial={{ from: '2026-12-01', until: '2026-12-08' }} onApply={change}/>);
  fireEvent.change(screen.getByLabelText('Until, exclusive (UTC)'), { target: { value: '2026-11-30' } });
  const apply = screen.getByRole('button', { name:'Apply range' });
  expect((apply as HTMLButtonElement).disabled).toBe(true);
  fireEvent.change(screen.getByLabelText('Until, exclusive (UTC)'), { target: { value: '2026-12-09' } });
  fireEvent.click(apply);
  expect(change).toHaveBeenCalledWith({ from:'2026-12-01', until:'2026-12-09' });
});
it('renders untrusted rich text literally and scrubs secret-valued fields', () => {
  const payload = '<img src=x onerror="window.compromised=true">';
  const { container } = render(<><Value value={payload}/><Table caption="Facts" data={[{ text:payload, apiKey:'private', nested:{ password:'private' } }]}/></>);
  expect(screen.getAllByText(payload)).toHaveLength(2);
  expect(container.querySelector('img')).toBeNull();
  expect(container.textContent).not.toContain('private');
});
it('shows exact metric values and missing or suppressed states in the accessible alternative', () => {
  render(<Series title="Spend" unit="USD" points={[
    { label:'First day', value:2.25 }, { label:'Second day', value:null }, { label:'Third day', value:null, state:'Suppressed' },
  ]}/>);
  const table = screen.getByRole('table', { name: 'Spend (USD)', hidden: true });
  expect(within(table).getByText('2.25')).toBeTruthy();
  expect(within(table).getByText('Suppressed')).toBeTruthy();
  expect(within(table).queryByText('0')).toBeNull();
});
it('opens a stage inspector with matching retained evidence', () => {
  render(<StageGraph stages={[{ role:'author', state:'Completed', prerequisites:[], actualProvider:'fixture-a' },
    { role:'review', state:'Waiting', prerequisites:['author'], provider:'fixture-b' }]}/>);
  fireEvent.click(screen.getByRole('link', { name:'review Waiting evidence' }));
  const inspector = screen.getByRole('heading', { name:'review evidence' }).parentElement!;
  expect(within(inspector).getByText('fixture-b')).toBeTruthy();
  expect(within(inspector).queryByText('fixture-a')).toBeNull();
});
