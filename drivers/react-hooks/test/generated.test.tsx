// check and gen are shared: one result for all who use a model, made again when anything that decides it changes. statewalk is the real
// one, behind a wrapper that logs each start.
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { appendFileSync, existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, utimesSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { defineHookDriver, runHookModel } from '../src/index.ts';
import { generatedFeatures } from '../src/generated.ts';

const REAL = process.env.STATEWALK ?? 'statewalk';

// The hook under test counts its renders' prop: a model small enough that the starts are what is tested.
const MODEL = (name: string, extra = '') => `model "${name}"
actor "app" role="app"
machine "Hook" {
    state "None" unborn=#true
    state "Mounted" initial=#true
    state "Unmounted" terminal=#true
    instance "h1" initial="None"
    action "mount" creates=#true { move from="None" to="Mounted"; roles "app"; }
    action "unmount" { move from="Mounted" to="Unmounted"; roles "app"; }
}
${extra}`;
const BROKEN = 'invariant "never-mounted" "count(Hook where state is Mounted) == 0"\n';

let dir: string;
let cache: string;
let model: string;
let statewalk: string;
let cwd: string;

const starts = (command?: string) => {
  const log = join(dir, 'starts');
  const all = existsSync(log) ? readFileSync(log, 'utf8').trim().split('\n') : [];
  return command ? all.filter((c) => c === command).length : all;
};

/** A statewalk command that logs its first argument, then does `before` and becomes the real one. */
function wrapper(name: string, before = '') {
  const file = join(dir, name);
  writeFileSync(file, `#!/bin/sh\necho "$1" >> '${join(dir, 'starts')}'\n${before}\nexec ${REAL} "$@"\n`);
  return `sh '${file}'`;
}

beforeEach(() => {
  cwd = process.cwd();
  dir = mkdtempSync(join(tmpdir(), 'swgen-'));
  cache = join(dir, 'cache');
  model = join(dir, 'm.kdl');
  writeFileSync(model, MODEL('m'));
  statewalk = wrapper('statewalk.sh');
});
afterEach(() => {
  process.chdir(cwd);
  rmSync(dir, { recursive: true, force: true });
});

describe('several hooks on one model', () => {
  const hook = (name: string) =>
    defineHookDriver<Record<string, never>, number>({ name, hook: () => 1, observe: ({ phase }) => ({ state: phase }) });

  it('start check and gen once, and run for each', async () => {
    process.chdir(dir);
    for (const name of ['a', 'b', 'c']) expect((await runHookModel(hook(name), { model, statewalk })).ok).toBe(true);
    expect(starts()).toEqual(['--version', 'check', 'gen', 'run', 'run', 'run']);
    expect(readdirSync(join(dir, 'node_modules', '.cache', 'statewalk-react-hooks'))).toHaveLength(1);
  });

  it('each report the failed check', async () => {
    process.chdir(dir);
    writeFileSync(model, MODEL('m', BROKEN));
    for (const name of ['a', 'b']) await expect(runHookModel(hook(name), { model, statewalk })).rejects.toThrow(/check m\.kdl failed[\s\S]*never-mounted/);
    expect(starts()).toEqual(['--version', 'check']);
  });
});

describe('the result is made again for', () => {
  it('a changed model, and served again for the text it had', async () => {
    const [first] = await generatedFeatures(statewalk, model, cache);
    writeFileSync(model, MODEL('renamed'));
    const [second] = await generatedFeatures(statewalk, model, cache);
    expect(second).not.toBe(first);
    expect(starts('gen')).toBe(2);
    writeFileSync(model, MODEL('m'));
    expect((await generatedFeatures(statewalk, model, cache))[0]).toBe(first);
    expect(starts('gen')).toBe(2);
  });

  it.each(['include "shared/notice.kdl"', 'include /* a comment */ "shared\\/notice.kdl"', 'include \\\n  "shared/notice.kdl"'])('a changed included file: %s', async (include) => {
    const record = (field: string) => `record "Notice" { field "${field}" type="string" initial="none"; }\n`;
    mkdirSync(join(dir, 'shared'));
    writeFileSync(model, MODEL('m', include + '\n'));
    // Not there yet is a problem of the model, and is over once the file is.
    await expect(generatedFeatures(statewalk, model, cache)).rejects.toThrow('there is no file');
    writeFileSync(join(dir, 'shared', 'notice.kdl'), record('text'));
    await generatedFeatures(statewalk, model, cache);
    await generatedFeatures(statewalk, model, cache);
    expect(starts('gen')).toBe(1);
    writeFileSync(join(dir, 'shared', 'notice.kdl'), record('title'));
    await generatedFeatures(statewalk, model, cache);
    expect(starts('gen')).toBe(2);
  });

  it('another version of the same command', async () => {
    const versioned = (v: string) => wrapper('versioned.sh', `[ "$1" = --version ] && { echo "statewalk ${v}"; exit; }`);
    await generatedFeatures(versioned('1.0.0'), model, cache);
    // The version is asked once per test file: a fresh copy of the module is the next one.
    const { generatedFeatures: later } = await import('../src/generated.ts?later' as string) as typeof import('../src/generated.ts');
    await later(versioned('1.0.0'), model, cache);
    expect(starts('gen')).toBe(1);
    const { generatedFeatures: upgraded } = await import('../src/generated.ts?upgraded' as string) as typeof import('../src/generated.ts');
    await upgraded(versioned('1.0.1'), model, cache);
    expect(starts('gen')).toBe(2);
  });

  it('a model edited while it was checked', async () => {
    const edited = join(dir, 'edited');
    writeFileSync(edited, MODEL('edited'));
    const editing = wrapper('editing.sh', `[ "$1" = gen ] && cp '${edited}' '${model}'`);
    const files = await generatedFeatures(editing, model, cache);
    expect(starts('gen')).toBe(2);
    expect(readdirSync(cache)).toHaveLength(1);
    expect(files.length).toBeGreaterThan(0);
  });
});

it('keeps the 100 entries used last', async () => {
  const [first] = await generatedFeatures(statewalk, model, cache);
  const ago = (hours: number) => new Date(Date.now() - hours * 3_600_000);
  // One used longest ago, 98 since, and one that a killed writer left aside before all of them.
  for (let i = 0; i < 98; i++) {
    mkdirSync(join(cache, `other${i}`));
    utimesSync(join(cache, `other${i}`), ago(2), ago(2));
  }
  mkdirSync(join(cache, 'killed.abc'));
  utimesSync(join(cache, 'killed.abc'), ago(9), ago(9));
  const entry = join(first, '..', '..');
  utimesSync(entry, ago(5), ago(5));

  writeFileSync(model, MODEL('second'));
  await generatedFeatures(statewalk, model, cache);
  expect(readdirSync(cache)).toHaveLength(100);
  expect(readdirSync(cache)).not.toContain('killed.abc');

  // Using the oldest makes it the newest: the next one out is another.
  writeFileSync(model, MODEL('m'));
  await generatedFeatures(statewalk, model, cache);
  writeFileSync(model, MODEL('third'));
  await generatedFeatures(statewalk, model, cache);
  expect(readdirSync(cache)).toHaveLength(100);
  expect(existsSync(first)).toBe(true);
  expect(starts('gen')).toBe(3);
});

it('a model error is stored; a crash is not, and leaves nothing behind', async () => {
  const flag = join(dir, 'crash');
  appendFileSync(flag, '');
  const crashing = wrapper('crashing.sh', `[ "$1" = gen ] && [ -e '${flag}' ] && { echo boom >&2; exit 134; }`);
  await expect(generatedFeatures(crashing, model, cache)).rejects.toThrow(/gen exited 134 with no JSON[\s\S]*boom/);
  expect(readdirSync(cache)).toEqual([]);
  rmSync(flag);
  expect((await generatedFeatures(crashing, model, cache)).length).toBeGreaterThan(0);

  writeFileSync(model, 'model "m"\n');
  for (let i = 0; i < 2; i++) await expect(generatedFeatures(statewalk, model, cache)).rejects.toThrow('declares no machine');
  expect(starts('check')).toBe(3);
});

it('writers at the same moment never show a partial entry, and all use one', async () => {
  // Each start takes its time after writing, so that an entry written in place would be seen half done.
  const slow = wrapper('slow.sh', `${REAL} "$@"; code=$?; sleep 0.2; exit $code`);
  let looks = 0;
  const look = setInterval(() => {
    if (!existsSync(cache)) return;
    for (const entry of readdirSync(cache).filter((e) => !e.includes('.'))) {
      const { files } = JSON.parse(readFileSync(join(cache, entry, 'result.json'), 'utf8')) as { files: string[] };
      for (const f of files) expect(readFileSync(join(cache, entry, 'features', f), 'utf8')).not.toBe('');
      looks++;
    }
  }, 1);
  try {
    const all = await Promise.all(Array.from({ length: 4 }, () => generatedFeatures(slow, model, cache)));
    expect(starts('gen')).toBe(4);
    for (const files of all) expect(files).toEqual(all[0]);
    await new Promise((r) => setTimeout(r, 20));
  } finally {
    clearInterval(look);
  }
  expect(looks).toBeGreaterThan(0);
  expect(readdirSync(cache)).toHaveLength(1);
});
