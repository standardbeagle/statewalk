/**
 * Builds the page: one HTML file with a component, its bindings and stand-in server, a plan and the player (player/app.ts). It asks the
 * network for nothing: everything is in the file, and its content security policy refuses the rest. Runs in Node, with Vite.
 */
import { createHash } from 'node:crypto';
import { basename, dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { build, loadConfigFromFile, mergeConfig, type InlineConfig } from 'vite';
import { afterTasks } from './after-tasks.ts';
import type { Plan } from './player/plan.ts';
import type { Fingerprint } from './player/report.ts';

export interface PageOptions {
  /** The module whose default export is the spec (defineHookDriver). */
  spec: string;
  plan: Plan;
  /** What the component needs of Vite: plugins, aliases, CSS. The entry, the output and React's build are set here. */
  vite?: InlineConfig;
  /** A Vite config file to take that from. */
  configFile?: string;
}

export interface BuiltPage {
  html: string;
  fingerprint: Fingerprint;
}

const PLAYER = join(dirname(fileURLToPath(import.meta.url)), 'player');
const ENTRY = 'statewalk-page-entry';
const DATA = 'statewalk-bundle';

const entry = (spec: string) => `
import * as React from 'react';
import { createRoot } from 'react-dom/client';
import * as fakeTimers from '@sinonjs/fake-timers';
import spec from ${JSON.stringify(resolve(spec))};
import { playerPage } from ${JSON.stringify(join(PLAYER, 'app.ts'))};
import { pageHost } from ${JSON.stringify(join(PLAYER, 'page-host.ts'))};
playerPage({ spec, host: pageHost({ React, createRoot, fakeTimers }), ...JSON.parse(document.getElementById('${DATA}').textContent) });
`;

const sha256 = (text: string) => createHash('sha256').update(text);

export async function buildPage({ spec, plan, vite = {}, configFile }: PageOptions): Promise<BuiltPage> {
  const project = configFile ? (await loadConfigFromFile({ command: 'build', mode: 'development' }, configFile))?.config : undefined;
  if (configFile && !project) throw new Error(`no Vite config in ${configFile}`);
  const { script, styles } = await compile(mergeConfig(project ?? {}, vite), spec);
  const planned = JSON.stringify(plan);
  const fingerprint = { plan: sha256(planned).digest('hex'), build: sha256(JSON.stringify([script, styles])).digest('hex') };
  // A `<` in JSON is only ever inside a string.
  const data = `{"fingerprint":${JSON.stringify(fingerprint)},"plan":${planned}}`.replace(/</g, '\\u003c');
  const policy = `default-src 'none'; script-src 'sha256-${sha256(script).digest('base64')}'; style-src 'unsafe-inline'; img-src data:; font-src data:; base-uri 'none'; form-action 'none'`;
  const html = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="${policy}">
<meta name="viewport" content="width=device-width">
<link rel="icon" href="data:,">
<title>statewalk</title>
<style>${styles}</style>
</head>
<body>
<script type="application/json" id="${DATA}">${data}</script>
<script>${script}</script>
</body>
</html>
`;
  return { html, fingerprint };
}

/** The page's code and styles, as they can stand inside an HTML file. */
async function compile(project: InlineConfig, spec: string): Promise<{ script: string; styles: string }> {
  const built = await build(
    mergeConfig(project, {
      configFile: false,
      logLevel: 'error',
      publicDir: false,
      mode: 'development',
      // The player needs React's act, which only its development build has.
      define: { 'process.env.NODE_ENV': '"development"' },
      plugins: [
        {
          // Vite makes a path of a library's entry.
          name: 'statewalk-page',
          enforce: 'pre',
          resolveId: (id: string) => (basename(id) === ENTRY ? `\0${ENTRY}` : undefined),
          load: (id: string) => (id === `\0${ENTRY}` ? entry(spec) : undefined),
        },
        {
          // React's act asks its module for Node's setImmediate. Where there is none it opens a message channel for every step and
          // closes none, and Safari gets slower with each: 2.7 s a scenario where it can be 9 ms.
          // The name is in two parts because Vite 7 rewrites `module.require`, which is why React puts it together too.
          // Vite 7 also has modules of its own named after this file, with a \0 before it and a ? after it.
          name: 'statewalk-react-act',
          enforce: 'pre',
          transform: (code: string, id: string) => (/^[^\0?]+\/react\/cjs\/react\.development\.js$/.test(id) ? `module['req' + 'uire'] = () => ({ setImmediate: ${afterTasks} });\n${code}` : undefined),
        },
      ],
      build: {
        write: false,
        minify: false,
        sourcemap: false,
        cssCodeSplit: false,
        assetsInlineLimit: Number.MAX_SAFE_INTEGER,
        lib: { entry: ENTRY, formats: ['iife'], name: 'statewalkPage', cssFileName: 'page' },
      },
    } satisfies InlineConfig),
  );
  const output = [built].flat().flatMap((b) => ('output' in b ? b.output : []));
  const text = (name: RegExp) => output.filter((o) => name.test(o.fileName)).map((o) => (o.type === 'chunk' ? o.code : String(o.source)));
  const [scripts, styles] = [text(/\.js$/), text(/\.css$/)];
  const other = output.length - scripts.length - styles.length;
  if (scripts.length !== 1 || other > 0) throw new Error(`the page has to be one script and its styles, and Vite made ${output.map((o) => o.fileName).join(', ')}`);
  return {
    // As the HTML parser hands it on, which is what the policy's hash is compared with.
    script: scripts[0].replace(/\r\n?/g, '\n').replaceAll('\0', '\\0').replace(/<(?=\/script|script)/gi, '\\x3c').replaceAll('<!--', '\\x3c!--'),
    styles: styles.join('\n').replace(/<(?=\/style)/gi, '\\3c '),
  };
}
