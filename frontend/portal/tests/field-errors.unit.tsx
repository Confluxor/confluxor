// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { afterEach, expect, it } from 'vitest';
import { Field } from '../src/ui';

afterEach(cleanup);

function Sample({ force }: { force?: boolean }) {
  const [value, setValue] = useState('');
  return <Field label="Code" force={force} error={value === 'ok' ? undefined : 'Type ok.'}>
    <input value={value} onChange={event => setValue(event.target.value)}/>
  </Field>;
}
const input = () => screen.getByLabelText('Code');

it('stays quiet until the field is left, then marks it and clears as soon as it is fixed', () => {
  render(<Sample/>);
  expect(screen.queryByText('Type ok.')).toBeNull();
  fireEvent.blur(input());
  const message = screen.getByText('Type ok.');
  expect(input().getAttribute('aria-invalid')).toBe('true');
  expect(input().getAttribute('aria-describedby')).toBe(message.id);
  expect(input().closest('.field')!.classList.contains('invalid')).toBe(true);
  fireEvent.change(input(), { target: { value: 'ok' } });
  expect(screen.queryByText('Type ok.')).toBeNull();
  expect(input().getAttribute('aria-invalid')).toBeNull();
});

it('shows the error without a visit when the form was submitted', () => {
  render(<Sample force/>);
  expect(screen.getByText('Type ok.')).toBeTruthy();
});
