/**
 * Reads a value a binding shows as one of a field's type, exactly as statewalk reads it from a driver's reply
 * (Values.FromJson). test/values.json is the table both are tested with.
 */
const INT = /^[+-]?\d+$/;

function minutes(text: string): number | undefined {
  if (INT.test(text)) return Number(text);
  const m = text.match(/^([+-]?\d+):(\d\d)$/);
  if (!m || Number(m[2]) >= 60) return undefined;
  const total = Math.abs(Number(m[1])) * 60 + Number(m[2]);
  return text.startsWith('-') ? -total : total;
}

function setOf(members: string[]): string {
  return [...new Set(members)].sort().join(', ') || 'none';
}

/** The value, or undefined when it is not one of the type. `node` is JSON: what a reply would have carried. */
export function readValue(type: string, node: unknown): string | number | boolean | undefined {
  if (type === 'set' && Array.isArray(node)) return node.every((m) => typeof m === 'string') ? setOf(node) : undefined;
  if (typeof node === 'number') {
    if (type === 'int' || type === 'minutes') return Number.isInteger(node) ? node : undefined;
    return type === 'string' ? JSON.stringify(node) : undefined;
  }
  if (typeof node === 'boolean') return type === 'bool' ? node : type === 'string' ? String(node) : undefined;
  if (typeof node !== 'string') return undefined;
  switch (type) {
    case 'int':
      return INT.test(node.trim()) ? Number(node) : undefined;
    case 'minutes':
      return minutes(node.trim());
    case 'bool':
      return node === 'true' ? true : node === 'false' ? false : undefined;
    case 'set':
      return node.trim() === 'none' ? 'none' : setOf(node.split(',').map((m) => m.trim()).filter((m) => m));
    default:
      return node;
  }
}

/** A value as statewalk's reports write it. */
export function show(value: unknown): string {
  return typeof value === 'string' ? `'${value}'` : String(value);
}
