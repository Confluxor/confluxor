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

it('shows a failed attempt as a red notice beside the folder button', () => {
  native(() => Promise.resolve({}));
  Object.assign(window, { confluxorSetupError: 'A chosen file is gone.',
    confluxorSetupDraft: { folder: '/code/app', files: ['src/c.py'], write: ['src/c.py'], check: 'true', image: '' } });
  view();
  const alert = screen.getByRole('alert');
  expect(alert.classList.contains('error')).toBe(true);
  expect(alert.closest('form')).toBeTruthy();
});

it('says what the check command is for', () => {
  native(() => Promise.resolve({}));
  Object.assign(window, { confluxorSetupDraft: { folder: '/code/app', files: ['src/c.py'], write: [], check: '', image: '' } });
  view();
  expect(screen.getByText(/A command that succeeds when your code still works/)).toBeTruthy();
});
