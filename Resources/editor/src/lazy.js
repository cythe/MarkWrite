/**
 * 按需加载重脚本。
 *
 * katex（1.5MB 目录 / 主文件 ~280KB）和 mermaid（3.2MB）不是每篇笔记都用得上，
 * 首屏强制下载解析它们会拖慢启动。这里改成第一次真正需要时再插 <script>，
 * 用 Promise 缓存结果；调用方拿到后自己重绘一次。
 *
 * 注意：CSP 是 script-src 'self'，所以路径必须是同源的相对路径。
 */

const cache = Object.create(null);

export function loadScript(src) {
  if (!cache[src]) {
    cache[src] = new Promise((resolve, reject) => {
      const s = document.createElement('script');
      s.src = src;
      s.async = true;
      s.onload = () => resolve();
      s.onerror = () => reject(new Error('加载失败: ' + src));
      document.head.appendChild(s);
    });
  }
  return cache[src];
}

export function ensureHljs() {
  return window.hljs ? Promise.resolve() : loadScript('vendor/highlight.min.js');
}

export function ensureKatex() {
  return window.katex ? Promise.resolve() : loadScript('vendor/katex/katex.min.js');
}

export function ensureMermaid() {
  return window.mermaid ? Promise.resolve() : loadScript('vendor/mermaid.min.js');
}
