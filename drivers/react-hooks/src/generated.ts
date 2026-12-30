/**
 * What `statewalk check` and `gen` make of a model, kept on disk so that every test and Vitest worker
 * that uses the model shares one result.
 *
 * An entry is a directory named by the hash of all that decides its content, so nothing is ever
 * invalidated: a changed model, included file or statewalk version has another name. It is written
 * aside and renamed into place, so an entry that exists is complete.
 */
import { spawn } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, renameSync, rmSync, writeFileSync } from 'node:fs';
import { basename, dirname, join, resolve } from 'node:path';

/** Part of every entry's name: raise it when the kit runs check or gen differently or stores something else. */
const FORMAT = 1;

/** An entry's result.json: the generated files, by name in its features/, or why there are none. */
type Entry = { files: string[] } | { failure: string };

interface Output {
  code: number;
  stdout: string;
  stderr: string;
}

export function sh(cmd: string, args: string[]): Promise<Output> {
  return new Promise((ok, fail) => {
    const quoted = args.map((a) => `'${a.replace(/'/g, `'\\''`)}'`).join(' ');
    const child = spawn(`${cmd} ${quoted}`, { shell: true, stdio: ['ignore', 'pipe', 'pipe'] });
    let stdout = '';
    let stderr = '';
    child.stdout.on('data', (d) => (stdout += d));
    child.stderr.on('data', (d) => (stderr += d));
    child.on('error', fail);
    child.on('close', (code) => ok({ code: code ?? -1, stdout, stderr }));
  });
}

export function parse(label: string, r: Output): any {
  try {
    return JSON.parse(r.stdout.slice(r.stdout.indexOf('{')));
  } catch {
    throw new Error(`statewalk ${label} exited ${r.code} with no JSON:\n${r.stdout}\n${r.stderr}`);
  }
}

const versions = new Map<string, Promise<string>>();

/** What `statewalk --version` says, asked once per command in this module's life (a test file, under Vitest). */
function versionOf(statewalk: string): Promise<string> {
  let version = versions.get(statewalk);
  if (!version) {
    version = sh(statewalk, ['--version']).then((r) => {
      if (r.code !== 0) throw new Error(`${statewalk} --version exited ${r.code}:\n${r.stdout}\n${r.stderr}`);
      return r.stdout.trim();
    });
    versions.set(statewalk, version);
  }
  return version;
}

// `include`, then blanks, comments and line continuations as statewalk's KDL reader skips them, then a quoted or bare name.
const INCLUDE = /\binclude\b"?(?:\s|\/\*[\s\S]*?\*\/|\\[ \t]*(?:\/\/[^\n]*)?\n)*("(?:[^"\\]|\\[\s\S])*"|[^\s;{}="]+)/g;

/** The files a model includes. One in a comment or a string counts too, which costs at most a needless check. */
function includesOf(model: string, text: string): string[] {
  return [...text.matchAll(INCLUDE)].map(([, name]) =>
    join(dirname(model), name.startsWith('"') ? name.slice(1, -1).replace(/\\([\s\S])/g, '$1') : name),
  );
}

/** A file's content, or null for one that cannot be read: statewalk says what is wrong with that. */
function contentOf(file: string): Buffer | null {
  try {
    return readFileSync(file);
  } catch {
    return null;
  }
}

function keyOf(statewalk: string, version: string, model: string): string {
  const content = contentOf(model);
  const files = [model, ...includesOf(model, content?.toString('utf8') ?? '')].map((file) => {
    const bytes = contentOf(file);
    return [file, bytes && createHash('sha256').update(bytes).digest('hex')];
  });
  return createHash('sha256').update(JSON.stringify([FORMAT, statewalk, version, files])).digest('hex').slice(0, 32);
}

/** The failure as an entry when it is the model's own; thrown when another try may go better (a full disk, a missing file). */
function failed(message: string, report: any): Entry {
  if (report.schema === 'statewalk.check/1' || (report.schema === 'statewalk.error/1' && report.kind === 'model')) return { failure: message };
  throw new Error(message);
}

/** Runs check and gen, writing into `dir`. */
async function generate(statewalk: string, model: string, dir: string): Promise<Entry> {
  const check = parse('check', await sh(statewalk, ['check', model, '--out', join(dir, 'check'), '--json']));
  if (!check.ok) {
    return failed(`statewalk check ${basename(model)} failed:\n${JSON.stringify(check.violations ?? check.problems ?? check, null, 2)}`, check);
  }
  const gen = parse('gen', await sh(statewalk, ['gen', model, '--out', join(dir, 'features'), '--json']));
  if (!gen.ok) return failed(`statewalk gen failed: ${JSON.stringify(gen)}`, gen);
  return { files: (gen.files as Array<{ path: string }>).map((f) => basename(f.path)) };
}

/**
 * The feature files `statewalk gen` writes for a model that `statewalk check` passes, made once and then
 * read from `cache`. Throws what is wrong with the model, each time it is asked. Workers that start at
 * the same moment may each make the result; the first to finish is the one all of them use.
 */
export async function generatedFeatures(
  statewalk: string,
  model: string,
  cache = resolve('node_modules', '.cache', 'statewalk-react-hooks'),
): Promise<string[]> {
  const version = await versionOf(statewalk);
  for (;;) {
    const key = keyOf(statewalk, version, model);
    const dir = join(cache, key);
    if (!existsSync(dir)) {
      mkdirSync(cache, { recursive: true });
      const aside = mkdtempSync(`${dir}.`);
      try {
        const made = await generate(statewalk, model, aside);
        // Edited while statewalk read it: this result belongs to neither text for certain.
        if (keyOf(statewalk, version, model) !== key) continue;
        writeFileSync(join(aside, 'result.json'), JSON.stringify(made));
        try {
          renameSync(aside, dir);
        } catch (e) {
          if (!existsSync(dir)) throw e; // else another worker was first
        }
      } finally {
        rmSync(aside, { recursive: true, force: true });
      }
    }
    const entry = JSON.parse(readFileSync(join(dir, 'result.json'), 'utf8')) as Entry;
    if ('failure' in entry) throw new Error(entry.failure);
    return entry.files.map((f) => join(dir, 'features', f));
  }
}
