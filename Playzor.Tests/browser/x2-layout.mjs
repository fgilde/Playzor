// node x2-layout.mjs <port> <name> [only]   the layout that comes back is the layout the user left; exits with 1 when a check fails
import { open, until, sleep } from './lib.mjs';
const [port, name, only] = [process.argv[2], process.argv[3], process.argv[4]];
const B = `http://localhost:${port}/`, P = `&preview=${encodeURIComponent(`http://localhost:${+port + 1}/`)}`;
let failed = 0; const check = (ok, what, detail = '') => { if (!ok) failed++; console.log(ok ? 'ok  ' : 'FAIL', what, ok ? '' : detail); };
async function scenario(title, query, body) {
  if (only && !title.includes(only)) return;
  console.log(`\n== ${title}`);
  const x = await open(`${name}-${title.replace(/\W+/g, '-')}`); const p = x.page;
  await x.ctx.addInitScript(() => {
    window.__w = []; const set = Storage.prototype.setItem; Storage.prototype.setItem = function (k, v) { if (k.includes('layout')) window.__w.push(k); return set.call(this, k, v); };
    if (localStorage.getItem('test.blockPopups') && window.top === window && !window.opener) window.open = () => null;
  });
  const t = {
    x, p, query,
    go: async (q = t.query) => { await p.goto(B + q + P); await until(async () => (await x.eds()).length, 60000, 'editor'); await sleep(2500); },
    tabs: () => p.locator('.dv-tab').allInnerTexts().then(l => l.map(s => s.trim()).sort().join()),
    has: async s => (await t.tabs()).split(',').includes(s),
    ls: k => p.evaluate(k => localStorage.getItem(k), `playzor.${new URLSearchParams(t.query).get('state')}.${k}.v1`),
    writes: () => p.evaluate(() => window.__w.length), clear: () => p.evaluate(() => { window.__w = []; }),
    tab: s => p.locator('.dv-tab', { hasText: s }),
    close: async s => { await t.tab(s).locator('.dv-default-tab-content').click(); await t.tab(s).locator('.dv-default-tab-action:not(.dv-tab-popout)').click(); await sleep(1200); },
    menu: async s => { await p.locator('.playzor-editor-toolbar button:has(path[d*="M3 3v8h8V3H3z"]), .playzor-editor-toolbar .mud-menu button').first().click(); await sleep(600); await p.locator('.mud-popover-open .mud-menu-item', { hasText: s }).click(); await sleep(1200); await p.keyboard.press('Escape'); await sleep(300); },
    layoutMenu: async s => { await p.locator('.playzor-editor-toolbar .mud-menu').nth(1).locator('button').first().click(); await sleep(600); await p.locator('.mud-popover-open .mud-menu-item', { hasText: s }).click(); await sleep(1500); },
    width: () => p.locator('.playzor-file-tree').first().evaluate(e => Math.round(e.closest('.dv-groupview, .dv-render-overlay')?.getBoundingClientRect().width ?? 0)),
    drag: async (dx, wait = 1200) => { const e = await p.locator('#playzor-editor-ed-1').boundingBox(); await p.mouse.move(e.x - 1, e.y + 200); await p.mouse.down(); await p.mouse.move(e.x + dx, e.y + 200, { steps: 15 }); await p.mouse.up(); await sleep(wait); },
    move: async s => { const b = await p.locator('#playzor-editor-ed-1').boundingBox(); await t.tab(s).locator('.dv-default-tab-content').hover(); await p.mouse.down(); await p.mouse.move(b.x + b.width / 2, b.y + 60, { steps: 10 }); await p.mouse.move(b.x + b.width / 2, b.y + 12, { steps: 10 }); await sleep(300); await p.mouse.up(); await sleep(1500); },
    alone: s => p.evaluate(s => [...document.querySelectorAll('.dv-groupview')].some(g => { const l = [...g.querySelectorAll('.dv-tab')].map(e => e.innerText.trim()); return l.length === 1 && l[0] === s; }), s),
    offers: () => p.locator('.playzor-session-offer').count(),
    pop: async s => { const [w] = await Promise.all([x.ctx.waitForEvent('page', { timeout: 15000 }), t.tab(s).locator('.dv-tab-popout').click()]); await sleep(2500); return w; },
    windows: () => x.ctx.pages().filter(o => o !== p),
    run: async () => { await x.run(); await sleep(3000); },
    openFile: async n => { await p.locator('.playzor-file-tree button').first().click(); await sleep(600); await p.locator('.mud-dialog input').last().fill(n); await p.keyboard.press('Enter'); await sleep(1500); },
    dead: () => p.evaluate(() => [...document.querySelectorAll('.dv-groupview, .dv-render-overlay')].filter(e => [...e.querySelectorAll('div')].some(d => !d.children.length && d.textContent === 'blazor')).length),
  };
  try { await t.go(query); await body(t); }
  catch (e) { check(false, 'the scenario ran', String(e).slice(0, 400)); }
  await x.shot('end').catch(() => 0);
  const errs = x.errs().filter(l => !/unload|ERR_FAILED|ERR_ABORTED|failed to create popout/.test(l)); check(!errs.length, 'no errors on the page', errs.slice(0, 3).join('\n'));
  await x.done();
}
const R = s => `?state=${s}&persist=0&remember=1`, S = s => `?state=${s}&restore=1`;

for (const [kind, q, key] of [['remembered', R('a'), 'layout.remembered'], ['session', S('b'), 'layout']]) {
  await scenario(`${kind} panels`, q, async t => {
    await sleep(1500); check(await t.writes() === 0, 'the start stores no layout', await t.writes());
    if (kind === 'session') await t.run(); // a session is there from the first save on
    for (const s of ['Console', 'Files', 'Errors']) {
      await t.close(s); await t.go(); check(!await t.has(s), `${s} closed: closed after a reload`, await t.tabs());
      check(await t.writes() === 0, '  and the start stores nothing', await t.writes());
    }
    await t.menu('Preview'); await t.go(); check(!await t.has('Preview'), 'Preview closed by the menu: closed after a reload', await t.tabs());
    for (const s of ['Files', 'Errors', 'Console', 'Preview']) { await t.menu(s); await t.go(); check(await t.has(s), `${s} reopened: there after a reload`, await t.tabs()); }
  });
  await scenario(`${kind} resize`, q, async t => {
    if (kind === 'session') await t.run();
    const first = await t.width(); await t.clear(); await t.drag(150); const now = await t.width();
    check(now > first + 80, 'the splitter moved', `${first} ${now}`); check(await t.writes() === 1, 'one write for the gesture', await t.writes());
    await t.go(); check(Math.abs(await t.width() - now) <= 3, 'the width after a reload', `${now} ${await t.width()}`);
    await t.drag(-90, 0); const last = await t.width(); await t.go(); check(last < now - 40 && Math.abs(await t.width() - last) <= 3, 'also when the reload follows at once', `${now} ${last} ${await t.width()}`);
  });
  await scenario(`${kind} move`, q, async t => {
    if (kind === 'session') await t.run();
    check(!await t.alone('Console'), 'Console shares its group'); await t.move('Console'); check(await t.alone('Console'), 'moved into a group of its own', await t.tabs());
    await t.go(); check(await t.alone('Console'), 'there after a reload', await t.tabs());
  });
  await scenario(`${kind} popout`, q, async t => {
    if (kind === 'session') await t.run();
    for (const s of ['Errors', 'Preview']) { // one of two tabs, and alone in its group
      let w = await t.pop(s); check(JSON.parse(await t.ls(key))?.popoutGroups?.length === 1, `${s} popped out: stored`, await t.ls(key));
      await t.go(); await sleep(1500); check(t.windows().length === 1, '  the window comes back with a reload', t.windows().length);
      check(await t.writes() === 0, '  which stores nothing', await t.writes());
      const before = await t.ls(key);
      // leaving the page closes the window; the page lives on until the answer comes
      await t.p.route(B + '?**', async r => { await sleep(1500); await r.continue(); }); await t.go(); await t.p.unroute(B + '?**'); await sleep(1500);
      check(await t.ls(key) === before && t.windows().length === 1, '  a slow reload keeps it', `${t.windows().length}`);
      await t.p.evaluate(() => localStorage.setItem('test.blockPopups', '1')); await t.go(); await sleep(1500);
      check(await t.has(s), '  popups blocked: the panel is in the dock', await t.tabs()); check(await t.ls(key) === before, '  and nothing is stored for it', (await t.ls(key))?.slice(-300));
      await t.p.evaluate(() => localStorage.removeItem('test.blockPopups')); await t.go(); await sleep(1500);
      [w] = t.windows(); await w?.evaluate(() => window.close()).catch(() => 0); await sleep(2000);
      check(!JSON.parse(await t.ls(key))?.popoutGroups, `${s} brought back: stored`, (await t.ls(key))?.slice(-300));
      await t.go(); await sleep(1000); check(t.windows().length === 0 && await t.has(s), '  in the dock after a reload', `${t.windows().length} ${await t.tabs()}`);
    }
  });
}
await scenario('both off', '?state=n&persist=0', async t => { await t.close('Files'); await t.drag(60).catch(() => 0); await t.close('Console'); check(await t.writes() === 0, 'nothing is stored', await t.writes()); await t.go(); check(await t.has('Files'), 'the first layout after a reload', await t.tabs()); });
await scenario('reset', R('e'), async t => { await t.close('Files'); check(!!await t.ls('layout.remembered'), 'stored'); await t.p.locator('#h-reset').click(); await sleep(2000); check(await t.has('Files'), 'the panel is back', await t.tabs()); check(await t.ls('layout.remembered') === null, 'nothing stored after the reset', await t.ls('layout.remembered')); await t.go(); check(await t.has('Files'), 'and after a reload', await t.tabs()); await t.close('Console'); await t.go(); check(!await t.has('Console'), 'a panel closed later is remembered', await t.tabs()); });
await scenario('small screen', R('g'), async t => {
  await t.close('Console'); const before = await t.ls('layout.remembered'); check(!!before, 'stored'); await t.clear();
  await t.p.setViewportSize({ width: 600, height: 800 }); await sleep(2000); check(await t.p.locator('.dv-tab').count() === 0, 'the dock is gone', await t.tabs()); check(await t.ls('layout.remembered') === before && await t.writes() === 0, 'its end stores nothing', await t.writes());
  await t.p.setViewportSize({ width: 1500, height: 900 }); await until(() => t.has('Files'), 10000); await sleep(1500); check(await t.writes() === 0, 'the dock that comes back stores nothing', await t.writes());
  await t.close('Files'); await t.go(); check(!await t.has('Files'), 'and is watched', await t.tabs());
});
await scenario('session tabs', S('t'), async t => { await t.openFile('Other.razor'); await t.close('Files'); await t.go(); check(await t.has('Other.razor') && !await t.has('Files'), 'the tab of the file and the closed panel after a reload', await t.tabs()); await t.close('Other.razor'); await t.go(); check(!await t.has('Other.razor'), 'the closed tab stays closed', await t.tabs()); });
await scenario('offered session', '?state=o', async t => {
  await t.openFile('Other.razor'); await t.go(); check(await t.p.locator('.playzor-session-offer').count() === 1, 'offered'); await t.close('Files'); await t.go();
  await t.p.locator('.playzor-session-offer button').first().click(); await sleep(3000); check(await t.has('Other.razor') && await t.has('Files'), 'what the user did before taking the offer did not change its layout', await t.tabs());
  await t.go('?state=o'); await t.close('Console'); await t.run(); await t.go(); await t.p.locator('.playzor-session-offer button').first().click(); await sleep(3000);
  check(!await t.has('Console') && !await t.has('Other.razor'), 'the session saved over it has the layout of the screen', await t.tabs());
});
for (const [kind, q] of [['restores', '?state=f&restore=1'], ['offers', '?state=f']]) await scenario(`first visit ${kind}`, q, async t => {
  await t.drag(150); await t.close('Console'); await t.menu('Files'); await t.menu('Files'); check(await t.ls('layout') === null, 'no session, no layout of one', await t.ls('layout'));
  await t.go(); check(await t.has('Console') && await t.has('Files'), 'the first layout after a reload', await t.tabs()); check(await t.offers() === 0, 'nothing is offered');
  await t.close('Errors'); await t.run(); await t.go(); if (kind === 'offers') { await t.p.locator('.playzor-session-offer button').first().click(); await sleep(3000); }
  check(!await t.has('Errors') && await t.has('Console'), 'the first save took the layout on screen along', await t.tabs());
});
await scenario('stray layout', '?state=y&restore=1', async t => {
  await t.close('Console'); await t.go(); check(await t.has('Console'), 'closed without a session: back after a reload', await t.tabs());
  await t.run(); await t.go(); check(await t.has('Console'), 'and still there after a run and a reload', await t.tabs());
});
await scenario('offer kept', '?state=k', async t => {
  await t.openFile('Other.razor'); const mine = await t.ls('layout'); await t.go(); check(await t.offers() === 1, 'offered');
  await t.menu('Console'); await t.move('Errors'); await t.p.locator('#h-reset').click(); await sleep(2000);
  check(await t.ls('layout') === mine, 'menu, move and reset leave its layout alone', await t.ls('layout'));
  await t.go(); await t.p.locator('.playzor-session-offer button').first().click(); await sleep(3000); check(await t.has('Other.razor') && await t.has('Console'), 'taken after a reload: its layout', await t.tabs());
});
await scenario('keyboard after a download', R('w'), async t => {
  await t.p.evaluate(() => window.dispatchEvent(new Event('beforeunload'))); await t.clear();
  await t.p.keyboard.press('Shift'); await t.tab('Console').locator('.dv-default-tab-action:not(.dv-tab-popout)').evaluate(e => e.click()); await sleep(1500);
  check(!await t.has('Console'), 'closed'); check(await t.writes() === 1, 'a change by keyboard is stored', await t.writes());
});
await scenario('dock without api', R('x'), async t => {
  const at = t.x.con.length; await t.p.evaluate(() => { window.Playzor.Dock.watch('t1', { containerRef: document.body }, null); window.Playzor.Dock.watch('t2', { containerRef: document.createElement('div') }, null); }); await sleep(33000);
  const warned = t.x.con.slice(at).filter(l => /^\[warning\].*Playzor/.test(l)); check(warned.length === 1, 'one warning', JSON.stringify(warned));
});
for (const extra of ['', '&remember=1']) {
  const q = `state=p${extra.length}&restore=1${extra}`;
  await scenario(`nuget off${extra}`, `?env=nuget&${q}`, async t => {
    const p = t.p; await p.locator('.playzor-status-button').last().click(); await sleep(2500);
    const b = await p.locator('#playzor-editor-ed-1').boundingBox(); await t.tab('Packages').hover(); await p.mouse.down(); await p.mouse.move(b.x + b.width / 2, b.y + 60, { steps: 10 }); await p.mouse.move(b.x + b.width / 2, b.y + 12, { steps: 10 }); await sleep(300); await p.mouse.up(); await sleep(1500);
    await t.run(); check((await t.ls('layout'))?.includes('"packages"'), 'the stored layout names the packages');
    await t.layoutMenu('Save layout'); await p.locator('.mud-dialog input').last().fill('mine'); await p.keyboard.press('Enter'); await sleep(1500);
    await t.go(); check(await t.has('Packages'), 'nuget on: there after a reload', await t.tabs());
    await t.go(`?env=nonuget&${q}`); check(!await t.has('Packages') && await t.dead() === 0, 'nuget off: no packages panel', `${await t.tabs()} dead ${await t.dead()}`); check(await t.has('Files') && await t.has('Preview'), 'the rest stays', await t.tabs()); await t.x.shot('off');
    await t.layoutMenu('mine'); check(!await t.has('Packages') && await t.dead() === 0 && await t.has('Files'), 'nor from a saved layout', `${await t.tabs()} dead ${await t.dead()}`);
  });
}
console.log(`\n${failed} checks failed`); process.exit(failed ? 1 : 0);
