// The player's core runs in a plain page, so nothing it loads may need Node or Vitest: every import is followed from its
// entries, types too, since a page's project type-checks them.
import { describe, expect, it } from 'vitest';
import { readFileSync } from 'node:fs';
import { dirname, join, relative } from 'node:path';
import ts from 'typescript';

const kit = join(process.cwd(), 'src');

/** Every module outside the kit that is imported on the way from the entry, with the file that does. */
function outside(entry: string, read = (file: string) => readFileSync(file, 'utf8')): string[] {
  const seen = new Set<string>();
  const found: string[] = [];
  const visit = (file: string) => {
    if (seen.has(file)) return;
    seen.add(file);
    for (const { fileName } of ts.preProcessFile(read(file), true, true).importedFiles) {
      if (fileName.startsWith('.')) visit(join(dirname(file), fileName));
      else found.push(`${relative(kit, file)}: ${fileName}`);
    }
  };
  visit(entry);
  return found.filter((f) => !f.endsWith(': react'));
}

describe('the player without Node or Vitest', () => {
  for (const entry of ['player/player.ts', 'player/page-host.ts', 'player/app.ts']) {
    it(`${entry} loads only the kit's own files and React's types`, () => {
      expect(outside(join(kit, entry))).toEqual([]);
    });
  }

  it('finds an import of either, however it is written and however deep', () => {
    const files: Record<string, string> = {
      'player/player.ts': "import { a } from './deep.ts';\nimport type { T } from 'vitest';",
      'player/deep.ts': "export const a = () => import('node:fs');\nexport * from 'node:path';",
    };
    expect(outside(join(kit, 'player/player.ts'), (f) => files[relative(kit, f)])).toEqual(['player/deep.ts: node:fs', 'player/deep.ts: node:path', 'player/player.ts: vitest']);
  });
});
