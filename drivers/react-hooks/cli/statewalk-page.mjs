#!/usr/bin/env node
// Writes the page that plays a model's plan in any browser (docs/react-hooks.md, "One page for any browser"):
//
//   node <kit>/cli/statewalk-page.mjs --model models/grid.kdl --spec src/grid.page.tsx --out grid.html
//
// --spec is the module whose default export is the spec. --config takes the plugins and aliases of a Vite config,
// --features plays that scenario file or directory instead of what `statewalk gen` writes, --statewalk names the command
// (default $STATEWALK, else statewalk on PATH). Needs Node 22.18 or later, which reads TypeScript.
import { writeFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { parseArgs } from 'node:util';
import { buildPage } from '../src/bundle.ts';
import { planOf } from '../src/generated.ts';

const option = { type: 'string' };
const { values } = parseArgs({ options: { model: option, spec: option, out: option, config: option, features: option, statewalk: option } });
if (!values.model || !values.spec || !values.out) {
  process.stderr.write('usage: statewalk-page --model <m.kdl> --spec <spec module> --out <page.html> [--config <vite config>] [--features <path>] [--statewalk <command>]\n');
  process.exit(2);
}
const plan = await planOf(values.statewalk ?? process.env.STATEWALK ?? 'statewalk', resolve(values.model), values.features && [resolve(values.features)]);
const { html, fingerprint } = await buildPage({ spec: values.spec, plan, configFile: values.config });
writeFileSync(values.out, html);
process.stdout.write(`${JSON.stringify({ out: resolve(values.out), bytes: Buffer.byteLength(html), scenarios: plan.scenarios.length, fingerprint })}\n`);
