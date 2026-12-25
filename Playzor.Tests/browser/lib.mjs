import { chromium } from 'playwright';
import fs from 'fs';
import { fileURLToPath } from 'url';
// screenshots, logs and downloads: the folder in PLAYZOR_OUT, else out/ next to the scripts (git ignores it)
export const OUT = (process.env.PLAYZOR_OUT ?? fileURLToPath(new URL('./out', import.meta.url))).replace(/[\\/]?$/, '/');
for (const folder of ['shots', 'logs']) fs.mkdirSync(OUT + folder, { recursive: true });
export async function open(name, opts = {}) {
  const browser = await chromium.launch();
  const ctx = await browser.newContext({ serviceWorkers: 'block', viewport: { width: opts.w ?? 1500, height: opts.h ?? 900 }, ignoreHTTPSErrors: true, permissions: ['clipboard-read', 'clipboard-write'], locale: opts.locale ?? 'en-US', ...(opts.ctx ?? {}) });
  const net = [], con = [];
  ctx.on('request', r => net.push(`${r.method()} ${r.url().slice(0, 300)}`));
  ctx.on('response', r => { if (r.status() >= 400) net.push(`!! ${r.status()} ${r.url().slice(0, 300)}`); });
  ctx.on('requestfailed', r => net.push(`!! failed ${r.url().slice(0, 200)} ${r.failure()?.errorText}`));
  ctx.on('console', m => { con.push(`[${m.type()}] ${m.text().slice(0, 1500)}`); });
  ctx.on('weberror', e => con.push(`[pageerror] ${e.error()?.stack ?? e.error()}`));
  const page = await ctx.newPage();
  const x = {
    browser, ctx, page, net, con,
    shot: async (n, p = page) => { await p.screenshot({ path: `${OUT}shots/${name}-${n}.png` }); },
    errs: () => con.filter(l => /^\[(error|pageerror)\]/.test(l)),
    roslyn: () => net.filter(l => /CodeAnalysis|Razor/i.test(l)),
    // editors: id -> text of every monaco editor in the page
    editors: () => page.evaluate(() => window.Playzor.Editor.getValues()),
    eds: () => page.evaluate(() => monaco.editor.getEditors().map(e => ({ host: e.getContainerDomNode().id, lang: e.getModel()?.getLanguageId(), text: e.getValue(), pos: e.getPosition(), top: e.getScrollTop(), focus: e.hasTextFocus() }))),
    markers: () => page.evaluate(() => monaco.editor.getModelMarkers({ owner: 'try-compiler' }).map(m => ({ line: m.startLineNumber, sev: m.severity, msg: m.message.slice(0, 90), host: monaco.editor.getEditors().find(e => e.getModel()?.uri.toString() === m.resource.toString())?.getContainerDomNode().id }))),
    diags: () => page.locator('.playzor-diag-row').allInnerTexts(),
    run: () => page.locator('.playzor-editor-body').first().evaluate(() => 0).then(() => page.locator('button:has(path[d*="M8 6.82"]), button.mud-success-text').first().click()),
    done: async () => {
      fs.writeFileSync(`${OUT}logs/${name}-net.log`, net.join('\n')); fs.writeFileSync(`${OUT}logs/${name}-console.log`, con.join('\n'));
      await browser.close();
    }
  };
  return x;
}
export const until = async (f, ms = 60000, what = '') => { const t = Date.now(); for (;;) { let v; try { v = await f(); } catch (e) { v = null; } if (v) return v; if (Date.now() - t > ms) { console.log('TIMEOUT', what || f.toString().slice(0, 120)); return null; } await new Promise(r => setTimeout(r, 200)); } };
export const sleep = ms => new Promise(r => setTimeout(r, ms));
