// @ts-check
import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';
import starlightLinksValidator from 'starlight-links-validator';

const SITE = 'https://dev.standardbeagle.com';
const BASE = '/statewalk';

export default defineConfig({
	site: SITE,
	base: BASE,
	integrations: [
		starlight({
			title: 'statewalk',
			logo: { src: './src/assets/icon.svg', alt: 'statewalk' },
			favicon: '/favicon.svg',
			components: { Head: './src/components/Head.astro' },
			social: [{ icon: 'github', label: 'GitHub', href: 'https://github.com/standardbeagle/statewalk' }],
			editLink: { baseUrl: 'https://github.com/standardbeagle/statewalk/edit/main/site/' },
			// A command or a line of output that is cut off on a phone cannot be read there.
			expressiveCode: { defaultProps: { wrap: true } },
			customCss: ['./src/styles/custom.css'],
			plugins: [starlightLinksValidator({ errorOnLocalLinks: false })],
			sidebar: [
				{ label: 'Your first model', slug: 'start/first-model' },
				{
					label: 'What it does',
					items: [
						{ label: 'Write down what can happen', slug: 'every-order' },
						{ label: 'Would your test notice?', slug: 'would-it-notice' },
						{ label: 'One model, every level', slug: 'one-model' },
					],
				},
				{ label: 'Reference', items: [{ label: 'Command line', slug: 'reference/cli' }] },
			],
		}),
	],
});
