#!/usr/bin/env node
// Plays pages (cli/statewalk-page.mjs) in real browsers on BrowserStack, one session per browser, one after another. Each session costs.
//
//   BROWSERSTACK_USERNAME=.. BROWSERSTACK_ACCESS_KEY=.. node <kit>/cli/browserstack.mjs --out results.json grid.html [more.html ...]
//
// --browsers safari,firefox,chrome (the default) picks from them. --tunnel names the BrowserStackLocal binary (default: on PATH).
// --hub <url> talks to another WebDriver server instead, such as a local geckodriver: then there is no tunnel and no key.
//
// The run happens inside the page. This only starts it and asks how far it is, every few seconds: a session that hears nothing for
// 90 s is ended. The pages are served on 127.0.0.1, and the tunnel may reach that one port and nothing else.
// Exit codes: 0 every page passed everywhere, 1 one did not, 2 something could not be run.
import { spawn } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import { basename, join } from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';
import { parseArgs } from 'node:util';

const HUB = 'https://hub-cloud.browserstack.com/wd/hub';
const ASK_EVERY_MS = 3_000;
/** No scenario takes this long: the page hangs. */
const STUCK_MS = 120_000;
const BROWSERS = {
  safari: { browserName: 'Safari', os: 'OS X', osVersion: 'Sequoia' },
  firefox: { browserName: 'Firefox', os: 'Windows', osVersion: '11' },
  chrome: { browserName: 'Chrome', os: 'Windows', osVersion: '11' },
};

const { values, positionals: files } = parseArgs({
  allowPositionals: true,
  options: { browsers: { type: 'string', default: 'safari,firefox,chrome' }, tunnel: { type: 'string', default: 'BrowserStackLocal' }, hub: { type: 'string', default: HUB }, out: { type: 'string' } },
});
const browsers = values.browsers.split(',');
const unknown = browsers.filter((b) => !(b in BROWSERS));
if (files.length === 0 || unknown.length > 0) {
  process.stderr.write(`${unknown.length ? `not known: ${unknown.join(', ')}\n` : ''}usage: statewalk-browserstack [--browsers ${Object.keys(BROWSERS).join(',')}] [--tunnel <binary>] [--hub <url>] [--out <results.json>] <page.html> ...\n`);
  process.exit(2);
}
const paid = values.hub === HUB;
const { BROWSERSTACK_USERNAME: user, BROWSERSTACK_ACCESS_KEY: key } = process.env;
if (paid && (!user || !key)) {
  process.stderr.write('BROWSERSTACK_USERNAME and BROWSERSTACK_ACCESS_KEY have to be set\n');
  process.exit(2);
}
// Asked to stop: the session and the tunnel end first, and what was played is kept. A second signal ends it at once.
const stopped = new AbortController();
for (const signal of ['SIGINT', 'SIGTERM']) process.once(signal, () => stopped.abort(new Error(`stopped by ${signal}`)));
const log = (text) => process.stderr.write(`${text}\n`);

/** One WebDriver command. */
async function send(method, path, body) {
  const headers = { 'content-type': 'application/json; charset=utf-8', ...(paid ? { authorization: `Basic ${Buffer.from(`${user}:${key}`).toString('base64')}` } : {}) };
  const reply = await fetch(`${values.hub}${path}`, { method, headers, body: body && JSON.stringify(body), signal: AbortSignal.timeout(180_000) });
  const text = await reply.text();
  let value;
  try {
    ({ value } = JSON.parse(text));
  } catch {
    throw new Error(`${method} ${path.replace(/\/session\/[^/]+/, '')}: ${reply.status} ${text.slice(0, 300)}`);
  }
  if (!reply.ok) throw new Error(`${method} ${path.replace(/\/session\/[^/]+/, '')}: ${value?.error}: ${value?.message}`);
  return value;
}

async function serve() {
  const server = createServer((request, response) => {
    const file = files[Number(request.url.match(/^\/(\d+)\.html$/)?.[1])];
    if (request.method !== 'GET' || !file) return void response.writeHead(404).end();
    response.writeHead(200, { 'content-type': 'text/html; charset=utf-8' }).end(readFileSync(file));
  });
  server.maxConnections = 32;
  server.requestTimeout = server.headersTimeout = 30_000;
  server.setTimeout(120_000);
  await new Promise((ok, fail) => server.once('error', fail).listen(0, '127.0.0.1', ok));
  return { port: server.address().port, close: () => (server.close(), server.closeAllConnections()) };
}

/** Lets BrowserStack's browsers reach the port. The key goes in a file that only this user can read: every process can see a command line. */
async function openTunnel(port) {
  const id = `statewalk-${randomUUID()}`;
  const dir = mkdtempSync(join(tmpdir(), 'swrh-bs-'));
  const config = join(dir, 'local.yml');
  writeFileSync(config, `key: ${key}\n`, { mode: 0o600 });
  const child = spawn(values.tunnel, ['--config-file', config, '--local-identifier', id, '--only', `localhost,${port},0`, '--only-automate', '--force-local', '--disable-dashboard'], { stdio: ['ignore', 'pipe', 'pipe'] });
  const ended = new Promise((ok) => child.once('close', ok).once('error', ok));
  const close = async () => {
    child.kill('SIGINT');
    await Promise.race([ended, sleep(10_000, undefined, { ref: false })]);
    child.kill('SIGKILL');
    rmSync(dir, { recursive: true, force: true });
  };
  let said = '';
  try {
    await new Promise((ok, fail) => {
      const hear = (data) => {
        said += data;
        if (/You can now access your local server/i.test(said)) ok();
      };
      child.stdout.on('data', hear);
      child.stderr.on('data', hear);
      child.once('error', fail);
      child.once('close', (code) => fail(new Error(`it ended with ${code}`)));
      setTimeout(() => fail(new Error('it was not ready in 60 s')), 60_000).unref();
    });
  } catch (e) {
    await close();
    throw new Error(`the tunnel ${values.tunnel} did not open: ${e.message}\n${said.replaceAll(key, '<key>').slice(-1000)}`);
  }
  // It has read the key, and a file would stay behind if this were killed.
  rmSync(dir, { recursive: true, force: true });
  return { id, close };
}

/** Plays every page in one session of a browser, and hands on each result as it comes. */
async function playIn(browser, origin, tunnel, keep) {
  const { browserName, os, osVersion } = BROWSERS[browser];
  const alwaysMatch = paid
    ? { browserName, browserVersion: 'latest', 'bstack:options': { os, osVersion, local: true, localIdentifier: tunnel.id, projectName: 'statewalk', buildName: 'statewalk page', sessionName: files.map((f) => basename(f)).join(' ').slice(0, 200) } }
    : { browserName: browserName.toLowerCase(), ...(browser === 'firefox' ? { 'moz:firefoxOptions': { args: ['-headless'] } } : {}), ...(browser === 'chrome' ? { 'goog:chromeOptions': { args: ['--headless=new'] } } : {}) };
  const { sessionId } = await send('POST', '/session', { capabilities: { alwaysMatch } });
  const inPage = async (script) => JSON.parse(await send('POST', `/session/${sessionId}/execute/sync`, { script: `return JSON.stringify(${script})`, args: [] }));
  try {
    for (const [i, file] of files.entries()) {
      await send('POST', `/session/${sessionId}/url`, { url: `${origin}/${i}.html` });
      const start = await inPage('statewalk.progress()');
      if (start.phase !== 'ready') throw new Error(`${file} is not ready: ${JSON.stringify(start)}`);
      await inPage('(statewalk.run().catch(() => undefined), null)');
      let [last, since] = ['', Date.now()];
      for (;;) {
        stopped.signal.throwIfAborted();
        const progress = await inPage('statewalk.progress()');
        if (progress.phase === 'done') break;
        if (progress.phase === 'broken') throw new Error(`${file} broke off: ${progress.error}`);
        const at = JSON.stringify(progress);
        if (at !== last) [last, since] = [at, Date.now()];
        else if (Date.now() - since > STUCK_MS) throw new Error(`${file} hangs at ${at}`);
        log(`${browser}: ${file}: ${progress.done} of ${progress.total}`);
        await sleep(ASK_EVERY_MS);
      }
      const result = await inPage('statewalk.result()');
      keep({ browser, file, result });
      const { counts, ms, scenarios, fingerprint } = result;
      log(`${browser}: ${file}: ${counts.pass} passed, ${counts.fail} failed, ${counts.error} errors, ${counts.not_checked} not checked; ${Math.round(ms)} ms, ${(ms / scenarios.length).toFixed(1)} each; plan ${fingerprint.plan.slice(0, 12)}, build ${fingerprint.build.slice(0, 12)}`);
    }
  } finally {
    await send('DELETE', `/session/${sessionId}`).catch((e) => log(`${browser}: the session was not ended: ${e.message}`));
  }
}

const results = [];
/** Written after every page: a session costs, and a later one can break off. */
const keep = (played) => {
  results.push(played);
  if (values.out) writeFileSync(values.out, `${JSON.stringify(results)}\n`);
};
let broken = false;
const server = await serve();
let tunnel;
try {
  if (paid) tunnel = await openTunnel(server.port);
  // Safari on BrowserStack does not take localhost through the tunnel; this name of theirs stands for it in every browser.
  const origin = `http://${paid ? 'bs-local.com' : '127.0.0.1'}:${server.port}`;
  for (const browser of browsers) {
    stopped.signal.throwIfAborted();
    try {
      await playIn(browser, origin, tunnel, keep);
    } catch (e) {
      broken = true;
      log(`${browser}: ${e.message}`);
    }
  }
} catch (e) {
  broken = true;
  log(e.message);
} finally {
  await tunnel?.close();
  server.close();
}
process.exitCode = broken ? 2 : results.every((r) => r.result.ok) ? 0 : 1;
