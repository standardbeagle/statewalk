import { afterEach, expect, it } from 'vitest';
import { existsSync, mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { createConnection } from 'node:net';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { listenForDriver, SOCKET_PATH_MAX } from '../src/socket.ts';

const made: string[] = [];
afterEach(() => made.splice(0).forEach((dir) => rmSync(dir, { recursive: true, force: true })));
function folder(...below: string[]): string {
  made.push(mkdtempSync(join(tmpdir(), 'swsock-')));
  const dir = join(made.at(-1)!, ...below);
  mkdirSync(dir, { recursive: true });
  return dir;
}

it.each([['a short', []], ['a very deep', ['d'.repeat(100), 'e'.repeat(100)]]])('listens where the system accepts it from %s work folder', async (_name, below) => {
  let joined = 0;
  const work = folder(...below);
  const { path, close } = await listenForDriver(work, (s) => (joined++, s.end()));
  expect(Buffer.byteLength(path)).toBeLessThanOrEqual(SOCKET_PATH_MAX);
  await new Promise((done) => createConnection(path).on('close', done).resume());
  expect(joined).toBe(1);
  close();
  if (dirname(path) !== work) expect(existsSync(dirname(path))).toBe(false);
});

it('says at once when it cannot listen', async () => {
  const work = folder();
  writeFileSync(join(work, 's'), '');
  await expect(listenForDriver(work, () => undefined)).rejects.toThrow('the driver could not listen on');
});
