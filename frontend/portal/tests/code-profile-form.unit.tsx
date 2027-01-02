// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { ProjectSettings } from '../src/pages/project-settings';
import { createScope, DataScope } from '../src/session';

const workspace = '00000000-0000-0000-0000-000000000001';
const path = `/api/v1/workspaces/${workspace}/projects/00000000-0000-0000-0000-000000000002`;

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('gives the code profile form the full width and says why the policy ID starts empty', async () => {
  vi.spyOn(globalThis, 'fetch').mockImplementation(async input => new URL(String(input)).pathname.endsWith('/profiles')
    ? Response.json({ profiles: [], after: null }) : Response.json({ members: [], after: null }));
  const { scope } = createScope('fixture', workspace, () => {}, new AbortController().signal);
  const validName = (value: unknown): value is string => typeof value === 'string' && value.length > 0;
  render(<DataScope scope={scope}><ProjectSettings path={path} name="Fixture" shared={false} administrator validName={validName}/></DataScope>);
  const input = await screen.findByLabelText('Enrolled policy ID');
  expect(input.closest('fieldset')!.classList.contains('form')).toBe(true);
  expect(screen.getByText('The saved policy ID is not shown here. Enter it each time you save.')).toBeTruthy();
  fireEvent.blur(screen.getByLabelText('Profile name'));
  fireEvent.blur(input);
  expect(screen.getByText('Enter a profile name of up to 120 characters without leading or trailing whitespace or control characters.')).toBeTruthy();
  expect(screen.getByText('Enter the enrolled policy ID from your operator: 36 characters. The all-zero example is not an ID.')).toBeTruthy();
});
