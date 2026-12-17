#!/usr/bin/env node
// Copies the kit into a project, pinned to this checkout's commit:
//   node <statewalk>/drivers/react-hooks/vendor.mjs <destination directory>
// It writes src/, cli/ and VENDORED (the statewalk commit and date). Re-run it to update; it replaces
// src/ and cli/ in the destination and touches nothing else there.
import { cpSync, mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { execFileSync } from 'node:child_process';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const dest = process.argv[2];
if (!dest) {
  process.stderr.write('usage: node vendor.mjs <destination directory>\n');
  process.exit(2);
}
const out = resolve(dest);
let commit = 'unknown';
let dirty = false;
try {
  commit = execFileSync('git', ['-C', here, 'rev-parse', 'HEAD'], { encoding: 'utf8' }).trim();
  dirty = execFileSync('git', ['-C', here, 'status', '--porcelain', '--', '.'], { encoding: 'utf8' }).trim() !== '';
} catch {
  /* not a git checkout: the stamp says unknown */
}
mkdirSync(out, { recursive: true });
for (const part of ['src', 'cli']) {
  rmSync(join(out, part), { recursive: true, force: true });
  cpSync(join(here, part), join(out, part), { recursive: true });
}
writeFileSync(
  join(out, 'VENDORED'),
  [
    'statewalk react-hooks driver kit, vendored. Do not edit here: change it upstream and re-vendor.',
    'source: https://github.com/standardbeagle/statewalk/tree/main/drivers/react-hooks',
    `commit: ${commit}${dirty ? ' (with uncommitted changes)' : ''}`,
    `vendored: ${new Date().toISOString().slice(0, 10)}`,
    'licence: MIT OR Apache-2.0',
    'update: node <statewalk checkout>/drivers/react-hooks/vendor.mjs <this directory>',
    '',
  ].join('\n'),
);
process.stdout.write(`vendored statewalk react-hooks ${commit.slice(0, 12)} into ${out}\n`);
