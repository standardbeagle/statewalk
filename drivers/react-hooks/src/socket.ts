/** The Unix socket a driver serves: a path the system accepts wherever the temp directory is, and a bind failure that is reported. */
import { createServer, type Socket } from 'node:net';
import { mkdtempSync, rmSync } from 'node:fs';
import { join } from 'node:path';

/** The longest socket path in bytes: sun_path (108 on Linux, 104 on macOS and the BSDs) less its closing NUL. */
export const SOCKET_PATH_MAX = process.platform === 'linux' ? 107 : 103;

export interface DriverSocket {
  /** The path to connect to. */
  path: string;
  /** Stops listening and removes the socket, and its directory when that was made here. */
  close(): void;
}

/** Listens in `work`, a private directory of the caller's that the caller removes. When a socket there would be longer than the system
 *  allows (a deep TMPDIR), it listens in a private directory of its own under /tmp. Rejects when the socket cannot be bound. */
export async function listenForDriver(work: string, onConnection: (socket: Socket) => void): Promise<DriverSocket> {
  const fits = Buffer.byteLength(join(work, 's')) <= SOCKET_PATH_MAX;
  const dir = fits ? work : mkdtempSync('/tmp/swrh-');
  const path = join(dir, 's');
  const server = createServer(onConnection);
  const close = () => {
    server.close();
    if (!fits) rmSync(dir, { recursive: true, force: true });
  };
  try {
    await new Promise<void>((ok, fail) => {
      server.once('error', fail);
      server.listen(path, () => {
        server.off('error', fail);
        ok();
      });
    });
  } catch (e) {
    close();
    throw new Error(`the driver could not listen on ${path} (${Buffer.byteLength(path)} bytes): ${(e as Error).message}`, { cause: e });
  }
  return { path, close };
}
