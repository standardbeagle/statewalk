// Draws the pictures a shared link shows, one for each page: public/og/<page>.png, 1200x630.
//   AGNT_ENGINE_DIR=<agnt>/site/screenshots node og.mjs      (its fonts and its playwright)
// Titles come from the pages. The counts are the films' own, so a figure that changes there changes here.
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url)), site = path.dirname(here);
const engine = path.resolve(process.env.AGNT_ENGINE_DIR);
const { chromium } = createRequire(path.join(engine, 'engine/demo.mjs'))('playwright');
(await import(path.join(engine, 'engine/lib/look.mjs'))).useEngineFonts();
const title = (page) => { const m = fs.readFileSync(path.join(site, 'src/content/docs', page), 'utf8').match(/^title: "?(.+?)"?$/m); assert(m, `${page} has no title`); return m[1]; };
const squares = (n, bad = 0) => `<div class="cells">${Array.from({ length: n }, (_, i) => `<i class="${i >= n - bad ? 'bad' : ''}"></i>`).join('')}</div>`;
const { paths } = JSON.parse(fs.readFileSync(path.join(here, 'films/every-order.json'), 'utf8')).figures;
const level = (name, ok) => `<p class="level ${ok ? '' : 'bad'}">${name}<b>${ok ? 'agrees' : 'differs'}</b></p>`;

const pages = {
	index: ['index.mdx', `<ol><li>Draft</li><li>Submitted</li><li>Rejected</li><li class="on">Draft</li></ol>`],
	'every-order': ['every-order.mdx', squares(paths)],
	'would-it-notice': ['would-it-notice.mdx', `<pre>case "wrong >= 2" {\n    <s>set "lock" "timed"</s>\n}</pre><p class="level">3 wrong passwords<b>found</b></p>`],
	'one-model': ['one-model.mdx', level('classes', true) + level('API', true) + level('page', false)],
	'start-first-model': ['start/first-model.mdx', `<div class="big">${squares(11, 2)}</div>`],
};
const icon = fs.readFileSync(path.join(site, 'src/assets/icon.svg'), 'utf8');
const html = (words, picture) => `<!doctype html><meta charset="utf-8"><style>
* { box-sizing: border-box; margin: 0; } body { width: 1200px; height: 630px; padding: 64px 68px; background: #06251c; color: #d8f3e3; font-family: 'Instrument Sans'; display: grid; grid-template: auto 1fr / 1.1fr 1fr; gap: 0 56px; }
.brand { display: flex; align-items: center; gap: 18px; font: 750 46px/1 'Bricolage Grotesque'; letter-spacing: -.03em; } .brand svg { width: 62px; height: 62px; }
h1 { align-self: center; font: 780 76px/1.02 'Bricolage Grotesque'; letter-spacing: -.035em; text-wrap: balance; } h1.long { font-size: 62px; } .picture { grid-area: 1 / 2 / 3 / 3; align-self: center; display: flex; flex-direction: column; gap: 16px; }
.cells { display: flex; flex-wrap: wrap; gap: 7px; } .cells i { width: 27px; height: 27px; border-radius: 6px; background: #74e6a6; } .cells .bad { background: #ff5c1a; } .big i { width: 92px; height: 92px; border-radius: 14px; margin: 4px; }
ol { list-style: none; padding: 0; display: grid; gap: 14px; } li, .level { background: #0b3b2e; border-radius: 12px; padding: 22px 28px; font-size: 36px; font-weight: 650; } li.on { background: #155744; box-shadow: inset 6px 0 #ff5c1a; }
.level { display: flex; justify-content: space-between; gap: 20px; } .level b { color: #74e6a6; } .level.bad { background: #cf2a10; color: #fff; } .level.bad b { color: #fff; }
pre { background: #031a13; border-radius: 12px; padding: 26px 28px; font: 500 28px/1.55 'JetBrains Mono'; font-variant-ligatures: none; } s { text-decoration: line-through 4px #ff5c1a; color: #8db8a4; }
</style><div class="brand">${icon}statewalk</div><h1 class="${words.length > 36 ? 'long' : ''}">${words}</h1><div class="picture">${picture}</div>`;

const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1200, height: 630 } });
fs.mkdirSync(path.join(site, 'public/og'), { recursive: true });
for (const [name, [file, picture]] of Object.entries(pages)) {
	await page.setContent(html(title(file), picture));
	await page.evaluate(() => document.fonts.ready);
	await page.screenshot({ path: path.join(site, 'public/og', `${name}.png`) });
}
await browser.close();
