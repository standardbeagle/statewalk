// Copies the repository's reference (../docs/cli.md) into the site, so that the site and the repository say the same thing
// from one source. `npm run build` and `npm run dev` run it; the copy is gitignored.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const site = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const out = path.join(site, 'src/content/docs/reference');
const GITHUB = 'https://github.com/standardbeagle/statewalk/blob/main';
const DESCRIPTION = "Every statewalk command and option, its exit codes, the JSON it prints and the protocol a driver speaks.";

const link = (target) => {
	if (/^[a-z]+:/i.test(target) || target.startsWith('#')) return target;
	return `${GITHUB}/${path.posix.normalize(path.posix.join('docs', target))}`;
};

const text = fs.readFileSync(path.join(path.dirname(site), 'docs/cli.md'), 'utf8');
if (!/^# .+\n/.test(text)) throw new Error('docs/cli.md does not start with its title');
const body = text.replace(/^# .+\n/, '').replace(/\]\(([^)\s]+)\)/g, (_, t) => `](${link(t)})`).trimStart();
fs.mkdirSync(out, { recursive: true });
fs.writeFileSync(path.join(out, 'cli.md'), `---
title: Command line
description: ${JSON.stringify(DESCRIPTION)}
editUrl: https://github.com/standardbeagle/statewalk/edit/main/docs/cli.md
---

${body}`);
console.log('reference/cli.md  <-  docs/cli.md');
