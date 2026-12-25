// the file tree after ApplyFileAsync / RemoveFileAsync. node x1-tree.mjs <tag> [base]
import { open, until, sleep } from './lib.mjs';
const tag = process.argv[2], base = process.argv[3] ?? 'http://localhost:5080/';
const x = await open(`x1-tree-${tag}`); const p = x.page; let bad = 0;
const host = async (path, id) => { const r0 = await p.locator('#h-result').innerText(); await p.evaluate(a => { for (const [i, v] of [['h-path', a], ['h-content', '<p>a</p>'], ['h-expected', '']]) { const e = document.getElementById(i); e.value = v; e.dispatchEvent(new Event('change', { bubbles: true })); } }, path); await sleep(100); await p.locator('#' + id).click(); await until(async () => await p.locator('#h-result').innerText() !== r0, 5000, 'host'); await sleep(500); };
const lit = () => p.locator('.playzor-file-tree .mud-treeview-item-selected').allInnerTexts().then(t => t.map(s => s.trim()));
const front = () => p.evaluate(() => [...document.querySelectorAll('.dv-active-tab')].map(t => t.innerText.trim()).filter(t => /razor/.test(t)));
const expect = async (what, name) => { const a = await lit(), t = await front(); const ok = a.length === 1 && (!name || a[0] === name) && t.some(f => f.endsWith(a[0])); if (!ok) bad++; console.log(ok ? 'ok  ' : 'FAIL', what, ok ? '' : `highlighted ${JSON.stringify(a)}, tab in front ${JSON.stringify(t)}`); };
const click = async path => { const n = path.split('/').pop(); await p.locator('.playzor-file-tree').getByText(n, { exact: true }).click({ timeout: 5000 }).catch(() => console.log('     not clickable:', path)); await sleep(900); await expect('  click ' + path, n); };
for (const file of ['Aa.razor', 'zz.razor', '__Zz.razor', 'New/Aa.razor', 'Parts/Aa.razor', 'Parts/Zz.razor']) {
  await p.goto(base + '?persist=0'); await until(async () => (await x.eds()).length, 90000); await sleep(1500); console.log('---', file);
  await host('Parts/Card.razor', 'h-apply-force'); await expect('a first file applied', '__Main.razor');
  await host(file, 'h-apply-force'); await expect('applied', '__Main.razor'); await x.shot(`${tag}-${file.replace(/\W/g, '-')}`);
  for (const f of [file, '__Main.razor', 'Parts/Card.razor', file]) await click(f);
  await host(file, 'h-remove'); await expect('removed while in front', null); await click('Parts/Card.razor');
  await host(file, 'h-apply-force'); await expect('added again', 'Card.razor'); await click(file); await click('Parts/Card.razor');
  await host(file, 'h-remove'); await expect('removed behind', 'Card.razor'); await click('__Main.razor'); await click('Parts/Card.razor');
}
// files the user creates, and a removal among them
await p.goto(base + '?persist=0&x=1'); await until(async () => (await x.eds()).length, 90000); await sleep(1500); console.log('--- created by the user');
for (const f of ['Bb.razor', 'Aa.razor', 'Parts/Cc.razor', 'Parts/Ab.razor']) { await p.locator('.playzor-file-tree button').first().click(); await sleep(800); await p.locator('.mud-dialog input').last().fill(f); await p.keyboard.press('Enter'); await sleep(1500); await expect('created ' + f, f.split('/').pop()); }
await host('Aa.razor', 'h-remove'); await expect('Aa removed', null); for (const f of ['__Main.razor', 'Bb.razor', 'Parts/Cc.razor', 'Parts/Ab.razor']) await click(f);
// a collapsed folder stays collapsed, whatever comes or goes before it; the others stay open
const folders = () => p.evaluate(() => [...document.querySelectorAll('.playzor-file-tree li')].filter(li => li.querySelector('.mud-collapse-container')).map(li => li.querySelector('.mud-treeview-item-content').innerText.trim() + (li.querySelector('.mud-collapse-container').className.includes('mud-collapse-entered') ? '' : '-')).join(' '));
const fold = async (what, want) => { const f = await folders(); if (f !== want) bad++; console.log(f === want ? 'ok  ' : 'FAIL', what, f === want ? '' : `folders ${f}, wanted ${want}`); };
const toggle = async n => { await p.locator('.playzor-file-tree .mud-treeview-item-content', { hasText: n }).first().locator('.mud-treeview-item-arrow button').click(); await sleep(700); };
const uiAdd = async f => { await p.locator('.playzor-file-tree button').first().click(); await sleep(800); await p.locator('.mud-dialog input').last().fill(f); await p.keyboard.press('Enter'); await sleep(1500); };
const uiDelete = async f => { const row = p.locator('.playzor-file-tree .mud-treeview-item-content', { hasText: f }); await row.hover(); await row.locator('button').last().click(); await sleep(800); await p.keyboard.press('Enter'); await sleep(300); const b = p.locator('.mud-dialog button'); if (await b.count()) await b.last().click(); await sleep(1200); };
for (const [how, add, del] of [['host', f => host(f, 'h-apply-force'), f => host(f, 'h-remove')], ['tree', uiAdd, f => uiDelete(f.split('/').pop())]]) {
  await p.goto(base + '?persist=0&x=' + how); await until(async () => (await x.eds()).length, 90000); await sleep(1500); console.log('--- collapsed, by the', how);
  for (const f of ['Parts/Card.razor', 'Parts/Sub/Deep.razor', 'Zoo/Ape.razor']) await host(f, 'h-apply-force');
  await fold('all open', 'Parts Sub Zoo'); await toggle('Sub'); await toggle('Zoo'); await fold('Sub and Zoo collapsed', 'Parts Sub- Zoo-');
  await add('Aaa/One.razor'); await fold('folder added before', 'Aaa Parts Sub- Zoo-');
  await add('Parts/Abc/Two.razor'); await fold('folder added before, one level down', 'Aaa Parts Abc Sub- Zoo-');
  await add('Aa.razor'); await fold('file added', 'Aaa Parts Abc Sub- Zoo-');
  await del('Parts/Abc/Two.razor'); await fold('folder removed before, one level down', 'Aaa Parts Sub- Zoo-');
  await del('Aaa/One.razor'); await fold('folder removed before', 'Parts Sub- Zoo-'); await del('Aa.razor'); await fold('file removed', 'Parts Sub- Zoo-');
  await x.shot(`${tag}-collapsed-${how}`); await toggle('Zoo'); await fold('opened again by the user', 'Parts Sub- Zoo'); await click('Zoo/Ape.razor');
}
const errs = x.errs().filter(e => !e.includes('already has context attribute')); if (errs.length) { bad++; console.log('FAIL page errors', x.errs()); }
console.log(bad ? `${bad} FAILED` : 'ALL OK'); await x.done(); process.exitCode = bad ? 1 : 0;
