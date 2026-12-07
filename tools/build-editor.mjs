/** 打包编辑器：Resources/editor/src/*.js → Resources/editor/app.bundle.js
 *  用法：npm run build
 */
import * as esbuild from 'esbuild';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');

await esbuild.build({
  entryPoints: [path.join(ROOT, 'Resources/editor/src/main.js')],
  bundle: true,
  format: 'iife',
  target: ['chrome110'],
  outfile: path.join(ROOT, 'Resources/editor/app.bundle.js'),
  legalComments: 'none',
  minify: true,           // 首屏少解析一半字节（1.0MB → ~0.45MB）
  logLevel: 'info',
});
