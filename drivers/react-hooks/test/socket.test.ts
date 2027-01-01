import { afterEach, expect, it } from 'vitest';
import { spawn } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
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

it('runs the driver command under a TMPDIR longer than a socket path', async () => {
  const deep = folder('d'.repeat(100), 'e'.repeat(100));
  const child = spawn(process.execPath, ['cli/statewalk-react-driver.mjs', 'sample/use-search.model.test.ts'], { env: { ...process.env, TMPDIR: deep } });
  let out = '';
  let err = '';
  child.stdout.on('data', (d) => (out += d));
  child.stderr.on('data', (d) => (err += d));
  child.stdin.end('{"id":1,"op":"hello"}\n{"id":2,"op":"bye"}\n');
  const code = await new Promise((done) => child.on('close', done));
  expect(out.trim().split('\n').map((line) => JSON.parse(line)), err).toMatchObject([{ id: 1, result: 'ok' }, { id: 2, result: 'ok' }]);
  expect(code, err).toBe(0);
  expect(readdirSync(deep).filter((name) => name.startsWith('swrd-'))).toEqual([]);
});
