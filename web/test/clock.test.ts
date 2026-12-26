import { expect, test } from 'vitest';
import { Clock } from '../src/clock.ts';

test('a phone clock 5 minutes wrong is corrected, using half the round trip', () => {
  let phone = 1_000_000;
  const clock = new Clock(() => phone);
  const ask = clock.ask();
  phone += 400; // there and back
  clock.answer(ask, 1_000_000 + 300_000 + 200);
  expect(clock.now()).toBe(phone + 300_000);
});

test('the quickest answer counts, not a slow one after it', () => {
  let phone = 0;
  const clock = new Clock(() => phone);
  const quick = clock.ask();
  phone += 100;
  clock.answer(quick, 5_050);
  const slow = clock.ask();
  phone += 4_000; // nearly all of it on the way back
  clock.answer(slow, 5_110);
  expect(clock.now()).toBe(phone + 5_000);
});

test('until an answer comes, the time in the first message is used', () => {
  const clock = new Clock(() => 50);
  expect(clock.known).toBe(false);
  clock.heard(9_000);
  expect([clock.known, clock.now()]).toEqual([true, 9_000]);
});

test('a phone clock put right while the page is open is noticed from the next message', () => {
  let phone = 0;
  const clock = new Clock(() => phone);
  const ask = clock.ask();
  clock.answer(ask, 1_000);
  expect(clock.heard(3_000)).toBe(false); // a message 2 s late is just late
  phone += 720_000;
  expect(clock.heard(1_000)).toBe(true);
  expect(clock.now()).toBe(1_000);
});

test('an answer to a question never asked is ignored', () => {
  const clock = new Clock(() => 50);
  clock.answer(99, 9_000);
  expect(clock.known).toBe(false);
});
