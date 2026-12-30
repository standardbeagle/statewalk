// The player on small plans written by hand: what each verdict is, and what a long walk changes.
import { describe, expect, it, vi } from 'vitest';
import { useState } from 'react';
import { defineHookDriver, describePlayFailure, HookSession, PlanPlayer, playerHost, type Plan } from '../src/index.ts';

vi.mock('react', async (importOriginal) => (await import('../src/react-instrument.ts')).instrumentReact(await importOriginal()));

/** A counter from 0; `n` is what it shows. Scenario k adds up to k+1; each can go on from the one before. */
function plan(over: Partial<Plan> = {}): Plan {
  const look = (state: string, n: number) => [{ state, fields: { n } }];
  const request = (action: string) => ({ text: `${action} on c as pat`, request: { op: 'perform' as const, machine: 'Counter', action, instance: 'c', actor: 'pat', args: {} } });
  return {
    schema: 'statewalk.plan/1', statewalk: 'test', model: 'counter', fixture: null,
    machines: { Counter: { view: false, fields: { n: 'int' } } },
    instances: [{ machine: 'Counter', instance: 'c' }],
    requests: [request('mount'), request('add')],
    looks: [[{ state: 'None', fields: {} }], look('Mounted', 0), look('Mounted', 1), look('Mounted', 2), look('Mounted', 3)],
    start: 0,
    scenarios: [
      { name: 'one', feature: 'f', steps: [{ do: 0, see: 1 }, { do: 1, see: 2 }] },
      { name: 'two', feature: 'f', steps: [{ do: 0, see: 1 }, { do: 1, see: 2 }, { do: 1, see: 3 }], join: { way: [], at: 2, needs: [0] } },
      { name: 'three', feature: 'f', steps: [{ do: 0, see: 1 }, { do: 1, see: 2 }, { do: 1, see: 3 }, { do: 1, see: 4 }], join: { way: [], at: 3, needs: [0, 1] } },
    ],
    notChecked: [{ what: 'refusals', why: 'none are sent' }],
    ...over,
  };
}

let mounts = 0;
/** `next` says what adding makes of the count, on the nth mount of the component. */
const counter = (next: (n: number, mount: number) => number, more: object = {}) =>
  defineHookDriver<object, { n: number; add(): void }>({
    name: 'counter',
    hookMachine: 'Counter',
    hook: () => {
      const [mount] = useState(() => ++mounts);
      const [n, set] = useState(0);
      return { n, add: () => set(next(n, mount)) };
    },
    actions: { add: ({ result }) => result!.add() },
    observe: ({ phase, result }) => ({ state: phase, fields: { n: result?.n } }),
    ...more,
  });

const player = async (spec: ReturnType<typeof counter>, p = plan(), walks = true) => new PlanPlayer(spec, p, await playerHost(), { walks });

describe('a plan played', () => {
  it('goes on over several scenarios on one mount, or mounts for each', async () => {
    const walked = await (await player(counter((n) => n + 1))).playAll();
    expect(walked).toMatchObject({ ok: true, walks: 1 });
    expect(walked.scenarios.map((s) => s.joined)).toEqual([false, true, true]);
    expect(await (await player(counter((n) => n + 1), plan(), false)).playAll()).toMatchObject({ ok: true, walks: 3 });
  });

  it('plays a scenario by itself from a fresh mount', async () => {
    const p = await player(counter((n) => n + 1));
    expect(await p.play(2)).toMatchObject({ outcome: 'pass', joined: false });
    expect(await p.play(0)).toMatchObject({ outcome: 'pass', joined: false });
    expect(await p.play(1)).toMatchObject({ outcome: 'pass', joined: true });
    expect(await p.play(2)).toMatchObject({ outcome: 'pass', joined: true });
    await p.close();
  });

  it('reports a failure of a walk from a fresh mount when it happens there too, and mounts for the next', async () => {
    const { ok, scenarios, walks } = await (await player(counter((n) => (n === 1 ? 5 : n + 1)))).playAll();
    expect(ok).toBe(false);
    expect(scenarios.map((s) => s.outcome)).toEqual(['pass', 'fail', 'fail']);
    expect(scenarios[1].failure).toMatchObject({ kind: 'data-mismatch', onlyInWalk: false, path: ['mount on c as pat', 'add on c as pat', 'add on c as pat'], mismatches: [{ instance: 'c.n', expected: '2', observed: '5' }] });
    expect(scenarios[2].joined).toBe(false);
    expect(walks).toBe(3);
  });

  it('says when a failure happens only in the long walk', async () => {
    mounts = 0;
    const { ok, scenarios } = await (await player(counter((n, mount) => (n === 1 && mount === 1 ? 5 : n + 1)))).playAll();
    expect(ok).toBe(false);
    expect(scenarios.map((s) => s.outcome)).toEqual(['pass', 'fail', 'pass']);
    // Its skipped steps were shown by the one that failed, so it is played whole.
    expect(scenarios[2].joined).toBe(false);
    expect(scenarios[1].failure!.onlyInWalk).toBe(true);
    expect(describePlayFailure(scenarios[1])).toContain('only in the long walk');
  });

  it('never counts what it could not check as passed', async () => {
    const cannot = await (await player(counter((n) => n + 1, { actions: { add: () => 'unsupported' } }))).playAll();
    expect(cannot.scenarios.map((s) => s.outcome)).toEqual(['not_checked', 'not_checked', 'not_checked']);
    expect(cannot.notChecked).toMatchObject([{ what: 'refusals' }, { what: 'add on c as pat', scenarios: ['one', 'two', 'three'] }]);
    const blind = await (await player(counter((n) => n + 1, { observe: ({ phase }: { phase: string }) => ({ state: phase }) }))).playAll();
    expect(blind.notChecked).toMatchObject([{ what: 'refusals' }, { what: 'Counter.n', scenarios: ['one', 'two', 'three'] }]);
  });

  it('tells a refusal, a broken binding and a wrong state apart', async () => {
    const kinds = async (more: object) => (await (await player(counter((n) => n + 1, more))).playAll()).scenarios[0];
    expect(await kinds({ actions: { add: () => ({ refused: 'full' }) } })).toMatchObject({ outcome: 'fail', failure: { kind: 'refused-allowed' } });
    expect(await kinds({ actions: { add: () => { throw new Error('no button'); } } })).toMatchObject({ outcome: 'error', failure: { kind: 'driver-fault' } });
    expect(await kinds({ observe: () => ({ state: 'Mounted', fields: { n: 0 } }) })).toMatchObject({ outcome: 'fail', failure: { kind: 'state-mismatch', at: null } });
    expect(await kinds({ observe: () => { throw new Error('no such cell'); } })).toMatchObject({ outcome: 'error' });
  });
});

it('leaves nothing on the page, however often either host mounted', async () => {
  const spec = counter((n) => n + 1, { hook: () => { throw new Error('no'); } });
  const session = new HookSession(counter((n) => n + 1));
  const mount = { op: 'perform', machine: 'Counter', action: 'mount', instance: 'c' } as const;
  for (let i = 0; i < 3; i++) {
    await session.handle({ op: 'reset' });
    expect(await session.handle(mount)).toEqual({ result: 'done' });
  }
  expect(document.body.children.length).toBe(1);
  await session.close();
  await (await player(counter((n) => n + 1), plan(), false)).playAll();
  await (await player(spec)).playAll();
  expect(document.body.children.length).toBe(0);
});

it('plays a scenario whole when one that showed its first steps did not pass, though the one before it did', async () => {
  const p = plan();
  p.scenarios[2].join!.needs = [0];
  const only = await player(counter((n) => n + 1), p);
  await only.play(1);
  expect(await only.play(2)).toMatchObject({ outcome: 'pass', joined: false });
});

it('fails when the walk, and only the walk, takes a step out of reach', async () => {
  let performs = 0;
  const cannot = (whole: boolean) => counter((n) => n + 1, { actions: { add: ({ result }: any) => (++performs === 2 || (whole && performs > 2) ? 'unsupported' : result.add()) } });
  const lost = await (await player(cannot(false))).playAll();
  expect(lost.scenarios[1]).toMatchObject({ outcome: 'fail', failure: { onlyInWalk: true } });
  performs = 0;
  const both = await (await player(cannot(true))).playAll();
  expect(both.scenarios[1]).toMatchObject({ outcome: 'not_checked' });
});

it('does not hold a step on the way against a scenario when the binding can never do it', async () => {
  const p = plan();
  p.requests.push({ text: 'wave on c as pat', request: { op: 'perform', machine: 'Counter', action: 'wave', instance: 'c', actor: 'pat', args: {} } });
  p.scenarios[1].join!.way = [{ do: 2, see: 2 }];
  const { scenarios } = await (await player(counter((n) => n + 1, { actions: { add: ({ result }: any) => result.add(), wave: () => 'unsupported' } }), p)).playAll();
  expect(scenarios.map((s) => s.outcome)).toEqual(['pass', 'pass', 'pass']);
});

it('keeps a failure of the walk that a fresh mount cannot get to check', async () => {
  let performs = 0;
  const spec = counter((n) => (n === 1 ? 5 : n + 1), { actions: { add: ({ result }: any) => (++performs > 2 ? 'unsupported' : result.add()) } });
  expect((await (await player(spec)).playAll()).scenarios[1]).toMatchObject({ outcome: 'fail', failure: { kind: 'data-mismatch' } });
});

it('stops a scenario whose test was given up before it plays the next', async () => {
  const p = await player(counter((n) => n + 1));
  const givenUp = p.play(2);
  await Promise.resolve();
  const next = p.play(0);
  await expect(givenUp).rejects.toThrow('was given up');
  expect(await next).toMatchObject({ outcome: 'pass' });
  await p.close();
});
