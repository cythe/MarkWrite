/** 连已开实例（带 remote-debugging-port）截一张页面图。用法: node tests/grab.mjs <port> <out.png> */
import WebSocket from 'ws';
import fs from 'node:fs';

const port = process.argv[2] || '9241';
const out = process.argv[3] || `${process.env.TEMP || '/tmp'}/mw-page.png`;

const list = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
const page = (list || []).find((t) => /mw\.localhost/.test(t.url || ''));
const ws = new WebSocket(page.webSocketDebuggerUrl, { perMessageDeflate: false });
await new Promise((r) => ws.on('open', r));
ws.send(JSON.stringify({ id: 1, method: 'Page.captureScreenshot', params: { format: 'png' } }));
ws.on('message', (b) => {
  const m = JSON.parse(b.toString());
  if (m.id === 1) {
    fs.writeFileSync(out, Buffer.from(m.result.data, 'base64'));
    console.log(out);
    process.exit(0);
  }
});
