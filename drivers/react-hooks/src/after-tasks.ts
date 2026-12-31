/**
 * setImmediate where there is none, as in a page: once the tasks that are due now have run. It closes both ports, because Safari
 * looks through every open one at each message. bundle.ts puts this function's text into React too, so it uses nothing from here.
 */
export function afterTasks(fn: () => void): void {
  const { port1, port2 } = new MessageChannel();
  port1.onmessage = () => {
    port1.close();
    port2.close();
    fn();
  };
  port2.postMessage(null);
}
