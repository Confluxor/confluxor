// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { PracticeSetup } from '../src/pages/practice-setup';

const many = Array.from({ length: 40 }, (_, index) => `src/big/f${String(index).padStart(2, '0')}.py`);
const box = (name: string) => screen.getByLabelText(name) as HTMLInputElement;
async function openFolder(files: string[]) {
  const practice = vi.fn().mockResolvedValue(true);
  Object.defineProperty(window, 'webkit', { configurable: true, value: { messageHandlers: {
    confluxorPractice: { postMessage: practice },
    confluxorFolder: { postMessage: vi.fn().mockResolvedValue({ folder: '/code/app', files }) },
  } } });
  render(<PracticeSetup workspace="w" project="p"><span/></PracticeSetup>);
  fireEvent.click(screen.getByRole('button', { name: 'Use my own folder' }));
  await screen.findByRole('button', { name: 'Set up with my folder' });
  return practice;
}

afterEach(() => { cleanup(); Reflect.deleteProperty(window, 'webkit'); });

it('keeps a partial choice in a folder with more than 32 files and says why', async () => {
  await openFolder(many);
  fireEvent.click(box('src/big/f00.py'));
  fireEvent.click(box('src/big/f01.py'));
  expect([box('src/big/f00.py').checked, box('src/big/f01.py').checked]).toEqual([true, true]);
  expect(box('src/big').disabled).toBe(true);
  expect(screen.getByText(/more than 32 files cannot be chosen at once/i)).toBeTruthy();
});

it('moves focus to the first wrong field and announces it on submit', async () => {
  const practice = await openFolder(['src/a.py']);
  fireEvent.click(box('src/a.py'));
  fireEvent.change(screen.getByLabelText('Container image for the check (optional)'), { target: { value: 'debian' } });
  fireEvent.click(screen.getByRole('button', { name: 'Set up with my folder' }));
  expect(document.activeElement).toBe(screen.getByLabelText(/^Check command/));
  expect(screen.getAllByRole('alert').map(item => item.textContent)).toContain('Write the command that checks the change.');
  expect(practice).not.toHaveBeenCalled();
});
