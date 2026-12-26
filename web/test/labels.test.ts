import { expect, test } from 'vitest';
import { choose, type Label } from '../src/labels.ts';

const label = (key: string, x: number, first = false): Label => ({ key, text: key, x, y: 100, alpha: 1, align: 'center', first, box: [x - 20, 88, x + 20, 104] });
const keys = (labels: Label[], taken: Label['box'][] = [], before: string[] = []) => choose(labels, taken, new Set(before)).map(l => l.key);

test('a label over a station name is left out', () => expect(keys([label('a', 100), label('b', 300)], [[110, 90, 180, 110]])).toEqual(['b']));

test('of two labels over each other one stays', () => expect(keys([label('a', 100), label('b', 110), label('c', 200)])).toEqual(['a', 'c']));

test('the one that was there stays, so they do not take turns', () => expect(keys([label('a', 100), label('b', 110)], [], ['b'])).toEqual(['b']));

test('a new label needs a little more room than one that is there', () => {
  expect(keys([label('a', 100), label('b', 142)])).toEqual(['a']);
  expect(keys([label('a', 100), label('b', 142)], [], ['a', 'b'])).toEqual(['a', 'b']);
});

test('the chosen one always has its label', () => expect(keys([label('a', 100), label('b', 100, true)], [[0, 0, 500, 500]], ['a'])).toEqual(['b']));
