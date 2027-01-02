// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { PracticeSetup } from '../src/pages/practice-setup';

const ids = { workspace: 'w', project: 'p' };
function native(folder?: () => Promise<unknown>) {
  const practice = vi.fn().mockResolvedValue(true);
  Object.defineProperty(window, 'webkit', { configurable: true, value: { messageHandlers: {
    confluxorPractice: { postMessage: practice },
    ...(folder && { confluxorFolder: { postMessage: vi.fn(folder) } }),
  } } });
  return practice;
}
const view = () => render(<PracticeSetup {...ids}><button type="button">Check setup again</button></PracticeSetup>);

afterEach(() => {
  cleanup();
  Reflect.deleteProperty(window, 'webkit');
  Reflect.deleteProperty(window, 'confluxorSetupError');
  Reflect.deleteProperty(window, 'confluxorSetupDraft');
});

it('offers nothing to set up outside the native window', () => {
  view();
  expect(screen.queryByRole('button', { name: 'Set up a practice run' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Use my own folder' })).toBeNull();
});

it('sends only the workspace and project for the sample repository', async () => {
  const practice = native();
  view();
  fireEvent.click(screen.getByRole('button', { name: 'Set up a practice run' }));
  await screen.findByText(/Restarting Confluxor/);
  expect(practice).toHaveBeenCalledWith(ids);
});

it('sends the chosen files and check for the folder the window returned', async () => {
  const practice = native(() => Promise.resolve({ folder: '/code/app', files: ['src/a.py', 'src/b.py'] }));
  view();
  fireEvent.click(screen.getByRole('button', { name: 'Use my own folder' }));
  const submit = await screen.findByRole('button', { name: 'Set up with my folder' });
  expect((submit as HTMLButtonElement).disabled).toBe(true);
  fireEvent.click(screen.getByLabelText('src/b.py'));
  fireEvent.change(screen.getByLabelText('Check command'), { target: { value: 'true' } });
  fireEvent.click(submit);
  await screen.findByText(/Restarting Confluxor/);
  expect(practice).toHaveBeenCalledWith({ ...ids, write: ['src/b.py'], check: 'true', image: '' });
});

it('shows why setup failed and restores what was entered', () => {
  native(() => Promise.reject(new Error('cancelled')));
  Object.assign(window, {
    confluxorSetupError: 'Docker is not running.',
    confluxorSetupDraft: { folder: '/code/app', files: ['src/a.py'], write: ['src/a.py'], check: 'make test', image: '' },
  });
  view();
  expect(screen.getByRole('alert').textContent).toContain('Docker is not running.');
  expect((screen.getByLabelText('src/a.py') as HTMLInputElement).checked).toBe(true);
  expect((screen.getByLabelText('Check command') as HTMLInputElement).value).toBe('make test');
});

const tree = () => native(() => Promise.resolve({ folder: '/code/app', files: ['src/app/a.py', 'src/app/b.py', 'src/c.py'] }));
const box = (name: string) => screen.getByLabelText(name) as HTMLInputElement;
async function openFolder() {
  view();
  fireEvent.click(screen.getByRole('button', { name: 'Use my own folder' }));
  await screen.findByRole('button', { name: 'Set up with my folder' });
}

it('shows files as a tree that can be collapsed and opened', async () => {
  tree();
  await openFolder();
  expect(box('src/app/a.py')).toBeTruthy();
  const toggle = screen.getByRole('button', { name: 'Collapse src/app' });
  expect(toggle.getAttribute('aria-expanded')).toBe('true');
  fireEvent.click(toggle);
  expect(screen.queryByLabelText('src/app/a.py')).toBeNull();
  fireEvent.click(screen.getByRole('button', { name: 'Expand src/app' }));
  expect(box('src/app/a.py')).toBeTruthy();
});

it('chooses a whole folder or every file, and marks a partly chosen folder', async () => {
  tree();
  await openFolder();
  fireEvent.click(box('src/app/a.py'));
  expect(box('src/app').indeterminate).toBe(true);
  expect(box('All files').indeterminate).toBe(true);
  fireEvent.click(box('src/app'));
  expect([box('src/app/a.py').checked, box('src/app/b.py').checked, box('src/c.py').checked]).toEqual([true, true, false]);
  fireEvent.click(box('All files'));
  expect(box('src/c.py').checked).toBe(true);
  fireEvent.click(box('All files'));
  expect(box('src/app/a.py').checked).toBe(false);
});

it('does not offer to choose more than 32 files at once', async () => {
  native(() => Promise.resolve({ folder: '/code/app', files: Array.from({ length: 33 }, (_, n) => `src/f${n}.py`) }));
  await openFolder();
  expect(box('All files').disabled).toBe(true);
});

it('marks a wrong image and a missing check on submit and does not restart', async () => {
  const practice = tree();
  await openFolder();
  fireEvent.click(box('src/c.py'));
  fireEvent.change(screen.getByLabelText(/Container image/), { target: { value: 'jkgljk' } });
  fireEvent.click(screen.getByRole('button', { name: 'Set up with my folder' }));
  expect(screen.getByText('Name the image by digest, like name@sha256: followed by 64 characters, or leave this empty.')).toBeTruthy();
  expect(screen.getByText('Write the command that checks the change.')).toBeTruthy();
  expect(screen.getByLabelText(/Container image/).getAttribute('aria-invalid')).toBe('true');
  expect(practice).not.toHaveBeenCalled();
});

it('shows a failed attempt as a red notice beside the folder button', () => {
  native(() => Promise.resolve({}));
  Object.assign(window, { confluxorSetupError: 'A chosen file is gone.',
    confluxorSetupDraft: { folder: '/code/app', files: ['src/c.py'], write: ['src/c.py'], check: 'true', image: '' } });
  view();
  const alert = screen.getByRole('alert');
  expect(alert.classList.contains('error')).toBe(true);
  expect(alert.closest('form')).toBeTruthy();
});

it('shows a failed check under the check field until the command is changed', () => {
  native(() => Promise.resolve({}));
  Object.assign(window, { confluxorSetupError: 'The check command failed: npm: not found',
    confluxorSetupDraft: { folder: '/code/app', files: ['src/c.py'], write: ['src/c.py'], check: 'npm test', image: '' } });
  view();
  const check = screen.getByLabelText('Check command');
  expect(check.getAttribute('aria-invalid')).toBe('true');
  expect(screen.getAllByText('The check command failed: npm: not found')).toHaveLength(1);
  fireEvent.change(check, { target: { value: 'true' } });
  expect(check.getAttribute('aria-invalid')).toBeNull();
});

it('says what the check command is for', () => {
  native(() => Promise.resolve({}));
  Object.assign(window, { confluxorSetupDraft: { folder: '/code/app', files: ['src/c.py'], write: [], check: '', image: '' } });
  view();
  expect(screen.getByText(/A command that succeeds when your code still works/)).toBeTruthy();
});
