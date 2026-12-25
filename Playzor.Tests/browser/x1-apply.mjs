// applyValue in real monaco. node x1-apply.mjs <tag> [base]
import { open, until, sleep } from './lib.mjs';
const tag = process.argv[2], base = process.argv[3] ?? 'http://localhost:5080/';
const x = await open(`x1-apply-${tag}`); const p = x.page;
await p.goto(base + '?persist=0'); await until(async () => (await x.eds()).length, 90000); await sleep(1500);
let bad = 0; const check = (name, ok, more = '') => { if (!ok) bad++; console.log(ok ? 'ok  ' : 'FAIL', name, ok ? '' : typeof more === 'string' ? more : JSON.stringify(more)); };
// every call: right after it the editor holds exactly the text it was given (line ends and byte order mark aside)
await p.evaluate(() => { window.__calls = 0; window.__wrong = []; const real = window.Playzor.Editor.applyValue; window.Playzor.Editor.applyValue = function (id, value) { real(id, value); const e = monaco.editor.getEditors().find(e => e.getContainerDomNode().id === id); if (!e) return; window.__calls++; const now = e.getModel().getValue(1), want = value.replace(/^\uFEFF/, '').replace(/\r\n?/g, '\n'); if (now !== want) window.__wrong.push([want.slice(0, 200), now.slice(0, 200)]); }; });
const exact = async name => { const [n, wrong] = await p.evaluate(() => { const r = [window.__calls, window.__wrong]; window.__calls = 0; window.__wrong = []; return r; }); check(`${name}: the editor holds exactly the applied text (${n} calls)`, n > 0 && wrong.length === 0, wrong.slice(0, 2)); };
const L = (n, from = 1) => Array.from({ length: n }, (_, i) => `<p>line ${i + from}</p>`);
const ABC = 'abcdefghijklmnopqrstuvwxyz0123456789ABCD';

// through the host's ApplyFileAsync: `change` gets the text of the moment, expected is that text
const apply = (change, arg) => p.evaluate(async ([change, arg]) => {
  const now = monaco.editor.getEditors()[0].getValue(), next = eval(change)(now, arg);
  for (const [id, v] of [['h-path', '__Main.razor'], ['h-expected', now], ['h-content', next]]) { const e = document.getElementById(id); e.value = v; e.dispatchEvent(new Event('change', { bubbles: true })); }
  const r0 = document.getElementById('h-result').innerText; document.getElementById('h-apply').click();
  for (let k = 0; k < 300; k++) { await new Promise(r => setTimeout(r, 10)); const r = document.getElementById('h-result').innerText; if (r !== r0) return r.split(':')[1]; } return 'none';
}, [change.toString(), arg]);
// straight to the script function, for texts a textarea would change (line ends, byte order mark)
const direct = text => p.evaluate(t => { const e = monaco.editor.getEditors()[0]; let edits = 0; const s = e.onDidChangeModelContent(() => edits++); window.Playzor.Editor.applyValue(e.getContainerDomNode().id, t); s.dispose(); return edits; }, text);
const start = (lines, sel, reveal, eol = '\r\n') => p.evaluate(([t, s, r]) => {
  const e = monaco.editor.getEditors()[0]; e.setValue(t); e.updateOptions({ readOnly: false });
  e.setSelection({ selectionStartLineNumber: s[0], selectionStartColumn: s[1], positionLineNumber: s[2] ?? s[0], positionColumn: s[3] ?? s[1] }); if (r) e.setScrollTop(e.getTopForLineNumber(r) + 7); e.focus();
}, [Array.isArray(lines) ? lines.join(eol) : lines, sel, reveal]);
const st = () => p.evaluate(() => { const e = monaco.editor.getEditors()[0], m = e.getModel(), s = e.getSelection(), c = e.getPosition();
  return { text: m.getValue(1), line: c.lineNumber, col: c.column, caretLine: m.getLineContent(c.lineNumber), left: m.getLineContent(c.lineNumber).slice(0, c.column - 1), sel: m.getValueInRange(s, 1), dir: s.getDirection(), y: e.getTopForLineNumber(c.lineNumber) - e.getScrollTop(), top: e.getScrollTop(), first: m.getLineContent(e.getVisibleRanges()[0].startLineNumber), focus: e.hasTextFocus() }; });
const z = async () => { await p.keyboard.press('Control+z'); await sleep(80); };

// --- typing while applies add, remove or change lines above, below and beside the caret
const typing = async (name, change, line, lineText, moved = 0, applies = 4) => {
  await start(L(200), [100, 1], 90); const s0 = await st();
  const t = p.keyboard.type(ABC, { delay: 80 }); const r = [];
  for (let i = 0; i < applies; i++) { await sleep(500); r.push(await apply(change, i)); }
  await t; await sleep(300); const s1 = await st();
  check(`${name}: all applied`, r.every(v => v === 'True'), r);
  check(`${name}: typed text whole, in its line`, s1.caretLine === ABC + lineText && s1.left === ABC, [s1.line, s1.caretLine]);
  check(`${name}: line ${line}`, s1.line === line, s1.line);
  check(`${name}: ${moved ? `inside the view, so ${moved} lines further on screen, no scroll` : 'not moved on screen'}`, Math.abs(s1.y - s0.y - moved * 19) < 1 && s1.focus, [s0.y, s1.y]);
  await exact(name);
  await x.shot(`${tag}-${name.replace(/\W+/g, '-')}`);
  return s1;
};
await typing('typing, lines inserted at the top', (now, i) => `inserted ${i}\r\n${now}`, 104, '<p>line 100</p>');
await typing('typing, look-alike lines inserted right above the caret line', (now, i) => now.replace(/(\r\n)([^\r\n]*<p>line 100<)/, `$1<p>line 99${i}</p>$1$2`), 104, '<p>line 100</p>', 4);
await typing('typing, lines above removed', now => now.replace(/^.*\r?\n/, ''), 96, '<p>line 100</p>');
await typing('typing, line right above removed', now => now.replace(/[^\r\n]*\r\n([^\r\n]*<p>line 100<)/, '$1'), 96, '<p>line 100</p>', -4);
await typing('typing, first line changed', (now, i) => now.replace(/^.*/, `first ${i}`), 100, '<p>line 100</p>');
await typing('typing, lines below added', (now, i) => `${now}\r\nbelow ${i}`, 100, '<p>line 100</p>');
await typing('typing, line right below added', (now, i) => now.replace(/(<p>line 100<\/p>)/, `$1\r\n<p>line 100${i}</p>`), 100, '<p>line 100</p>');

// --- several places in one apply, while typing
await typing('typing, changed above, below and far below at once', (now, i) => `top ${i}\r\n` + now.replace(/<p>line 120.*/, `<p>line 120 v${i}</p>`).replace(/<p>line 180.*/, `$&\r\nfar ${i}`), 104, '<p>line 100</p>');
await typing('typing, lines added above and a line changed below', (now, i) => now.replace(/<p>line 50</, `a ${i}\r\nb ${i}\r\n$&`).replace(/<p>line 105.*/, `<p>line 105 v${i}</p>`), 108, '<p>line 100</p>');
await typing('typing, lines removed above and added below', (now, i) => now.replace(/^.*\r\n.*\r\n/, '').replace(/<p>line 110.*/, `$&\r\nbelow ${i}`), 92, '<p>line 100</p>');

// --- the scenario of b9b.mjs as it was: 60 lines, line 30, one line at the top per apply
await start(L(60), [30, 1], 25); const b0 = await st(); { const t = p.keyboard.type(ABC, { delay: 80 }); for (let i = 0; i < 4; i++) { await sleep(500); await apply((now, i) => `inserted ${i}\r\n${now}`, i); } await t; await sleep(300); }
const b1 = await st(); check('b9b insert: 40 characters in one line, still line 30', b1.caretLine === ABC + '<p>line 30</p>', b1.caretLine); await exact('b9b insert'); check('b9b insert: line 34 now, not moved on screen', b1.line === 34 && b1.y === b0.y, [b1.line, b0.y, b1.y]);

// --- typing at the end of the text while lines are appended
await start(L(20), [20, 15]); { const t = p.keyboard.type(ABC, { delay: 60 }); for (let i = 0; i < 3; i++) { await sleep(500); await apply((now, i) => `${now}\r\nmore ${i}`, i); } await t; await sleep(200); }
{ const s = await st(); check('typing at the end, lines appended', s.caretLine === '<p>line 20</p>' + ABC, s.caretLine); await exact('typing at the end'); }

// --- single applies
const one = async (name, sel, change, expect, lines = L(200), reveal = 90) => { await start(lines, sel, reveal); const a = await st(); const r = await apply(change); const b = await st(); const m = expect(a, b); check(name, r === 'True' && m === true, [r, m, { ...b, text: undefined }]); await exact(name); return [a, b]; };
await one('caret line changed left of the caret', [100, 9], now => now.replace('<p>line 100', '<p class="new">line 100'), (a, b) => b.left === '<p class="new">line ' && Math.abs(a.y - b.y) < 1 && a.top === b.top);
await one('caret line shortened left of the caret', [100, 9], now => now.replace('<p>line 100', 'line 100'), (a, b) => b.left === 'line ' && a.top === b.top);
await one('below the caret: nothing moves', [100, 9], now => now.replace('line 150', 'line 150\r\nx\r\ny'), (a, b) => b.left === '<p>line ' && b.line === 100 && a.top === b.top);
await one('inside the visible lines: no scroll', [100, 9], now => now.replace('<p>line 95</p>', '<p>line 95</p>\r\nx\r\ny'), (a, b) => a.top === b.top && b.line === 102 && b.left === '<p>line ');
await one('caret below the view, change above it: the seen lines stay', [150, 9], now => 'x\r\ny\r\n' + now, (a, b) => a.first === b.first && b.top > a.top && b.left === '<p>line ');
await one('look-alike line put right above the first visible one', [100, 9], now => now.replace('<p>line 90<', '<p>line 9x</p>\r\n<p>line 90<'), (a, b) => b.first === a.first && Math.abs(a.y - b.y) < 1);
await one('line right above the first visible one removed', [100, 9], now => now.replace('<p>line 89</p>\r\n', ''), (a, b) => b.first === a.first && Math.abs(a.y - b.y) < 1);
await one('changed on both sides of the caret, as many lines: same place', [100, 9], now => now.replace('line 5<', 'line five<').replace('line 150', 'line onefifty'), (a, b) => b.line === 100 && b.left === '<p>line ' && a.top === b.top);
const S = [100, 4, 103, 9], same = (a, b) => a.sel.length > 40 && a.sel === b.sel && a.dir === b.dir;
await one('selection, lines added above', S, now => 'x\r\ny\r\n' + now, same);
await one('selection backwards, lines added above', [103, 9, 100, 4], now => 'x\r\ny\r\n' + now, same);
await one('selection, lines removed above', S, now => now.replace(/^(.*\r\n){3}/, ''), same);
await one('selection, line below changed', S, now => now.replace('line 104', 'new 104\r\nx'), same);
await one('selection of whole lines, line inserted at its end', [100, 1, 103, 1], now => now.replace('<p>line 103<', 'new\r\n<p>line 103<'), same);
await one('selection of whole lines, line inserted at its start', [100, 1, 103, 1], now => now.replace('<p>line 100<', 'new\r\n<p>line 100<'), same);
await one('selection, changed left of it in its first line', S, now => now.replace('<p>line 100', '<b><p>line 100'), same);
await one('line put in under the half visible first one: no scroll', [100, 9], now => now.replace('<p>line 91<', 'x\r\n<p>line 91<'), (a, b) => a.top === b.top && b.line === 101 && b.left === '<p>line ');
await one('last line in view, its text changed: no scroll', [200, 1], now => now + 'x', (a, b) => a.top === b.top, L(200), 200);
await start(['\u{1F600}', 'b'], [2, 2]); await direct('\u{1F601}\nb'); { const s = await st(); check('emoji sharing its first half, whole', s.text === '\u{1F601}\nb' && s.left === 'b', s); await exact('emoji'); }

// --- several places in one apply
await one('caret line changed, lines added at the top', [100, 9], now => 'x\r\ny\r\n' + now.replace('<p>line 100', '<p class="new">line 100'), (a, b) => b.line === 102 && b.left === '<p class="new">line ' && Math.abs(a.y - b.y) < 1);
await one('caret line changed, lines added right above it', [100, 9], now => now.replace('<p>line 100', 'x\r\ny\r\n<p class="new">line 100'), (a, b) => b.line === 102 && b.left === '<p class="new">line ');
await one('caret line and both neighbours changed', [100, 9], now => now.replace('line 99', 'line 99a').replace('<p>line 100', '<p id="n">line 100').replace('line 101', 'line 101a'), (a, b) => b.line === 100 && b.left === '<p id="n">line ');
await one('caret line removed, more lines above', [100, 9], now => 'x\r\n' + now.replace('<p>line 100</p>\r\n', ''), (a, b) => b.caretLine === '<p>line 101</p>');
await one('selection, changed on both sides, lines added and removed', S, now => 'x\r\ny\r\n' + now.replace('<p>line 40</p>\r\n', '').replace('line 104', 'new 104\r\nx').replace('<p>line 150</p>\r\n', ''), (a, b) => same(a, b) && Math.abs(a.y - b.y) < 1);
await one('selection of whole lines, lines put in at both ends', [100, 1, 103, 1], now => now.replace('<p>line 103<', 'e\r\n<p>line 103<').replace('<p>line 100<', 's\r\n<p>line 100<'), same);
await one('seen lines stay, changes above, in and below the view', [100, 9], now => 'x\r\ny\r\n' + now.replace('<p>line 40</p>\r\n', '').replace('line 95<', 'line 95<b><').replace('line 150', 'line 150\r\nz'), (a, b) => a.first === b.first && Math.abs(a.y - b.y) < 1);
{ await start(L(200), [100, 9], 90); const a = (await st()).text; await apply(now => 'x\r\n' + now.replace('line 50<', 'fifty<').replace('line 150', 'line 150\r\nz')); const b = (await st()).text; await z(); check('three places are one undo step', b !== a && (await st()).text === a); await exact('three places, undone'); }

// --- size: the time of the call is measured in the page
const timed = async (name, build, ok) => { const r = await p.evaluate(([build]) => { const e = monaco.editor.getEditors()[0], m = e.getModel(), id = e.getContainerDomNode().id, times = [];
    for (let i = 0; i < 9; i++) { const lines = Array.from({ length: 5000 }, (_, i) => `    <p class="c${i % 7}">line ${i + 1} of the text</p>`); e.setValue(lines.join('\n')); e.setPosition({ lineNumber: 2500, column: 9 }); e.setScrollTop(e.getTopForLineNumber(2490) + 7); var y = e.getTopForLineNumber(2500) - e.getScrollTop();
      var next = eval(build)(lines).join('\n'); const t = performance.now(); window.Playzor.Editor.applyValue(id, next); times.push(performance.now() - t); }
    const c = e.getPosition(); return { ms: times.sort((a, b) => a - b).map(t => +t.toFixed(1)), right: m.getValue(1) === next, caret: m.getLineContent(c.lineNumber).slice(c.column - 1), dy: e.getTopForLineNumber(c.lineNumber) - e.getScrollTop() - y }; }, [build.toString()]);
  check(name, r.right && ok(r), r); await exact(name); console.log(`     ${name}: ms ${r.ms.join(' ')}`); };
const kept = r => r.caret === 'lass="c0">line 2500 of the text</p>'.replace('c0', 'c' + (2499 % 7)) && Math.abs(r.dy) < 1;
await timed('5000 lines, 100 scattered changes', l => l.flatMap((s, i) => i % 50 === 10 ? [s + '!', 'added'] : i % 50 === 30 ? [] : [s]), kept);
await timed('5000 lines, every 20th changed (at the bound)', l => l.map((s, i) => i % 20 === 3 ? s + '!' : s), kept);
await timed('5000 lines, every 10th changed (beyond the bound)', l => l.map((s, i) => i % 10 === 3 ? s + '!' : s), kept);
await timed('5000 lines, all but the caret line changed, two added on top (beyond the bound)', l => ['x', 'y', ...l.map((s, i) => i === 2499 ? s : s + '!')], r => kept(r));
await timed('5000 lines, all changed (beyond the bound)', l => l.map(s => '  ' + s), r => r.caret.includes('line 2500 of'));

// --- random edits of lines that are all different: the caret, the selection and one undo step
{ const r = await p.evaluate(() => { const e = monaco.editor.getEditors()[0], id = e.getContainerDomNode().id, m = e.getModel(), rnd = n => Math.random() * n | 0; let n = 0; const f = [];
    for (let t = 0; t < 1500; t++) { const lines = Array.from({ length: 5 + rnd(40) }, (_, i) => `line ${t}.${i}`), from = rnd(lines.length), to = Math.min(lines.length - 1, from + rnd(4)), c1 = 1 + rnd(5), c2 = c1 + 1 + rnd(3);
      const next = lines.flatMap((s, i) => { const keep = i >= from && i <= to; const r = rnd(8); return [...(r === 0 && (i <= from || i > to) ? [`new ${rnd(9)}`] : []), ...(keep || r > 2 ? [s] : r === 1 ? [] : [s.replace('line', 'LINE ')])]; });
      e.setValue(lines.join('\n')); e.setSelection({ startLineNumber: from + 1, startColumn: c1, endLineNumber: to + 1, endColumn: c2 }); const sel = m.getValueInRange(e.getSelection(), 1);
      window.Playzor.Editor.applyValue(id, next.join('\n')); if (m.getValue(1) !== next.join('\n') || m.getValueInRange(e.getSelection(), 1) !== sel) { f.push([lines, next, sel, m.getValueInRange(e.getSelection(), 1)]); } else n++; }
    return [n, f[0]]; }); check('1500 random line edits: text right, selection on the same text', r[0] === 1500, r); await exact('random line edits'); }

// --- a marker goes with its text
await start(L(60), [30, 1]); await p.evaluate(() => { const m = monaco.editor.getEditors()[0].getModel(); monaco.editor.setModelMarkers(m, 'x1', [{ startLineNumber: 40, startColumn: 1, endLineNumber: 40, endColumn: 5, message: 'm', severity: 8 }]); });
await apply(now => 'x\r\n' + now); await sleep(200); { const m = await p.evaluate(() => monaco.editor.getEditors()[0].getModel().getAllDecorations().filter(d => /squiggly/.test(d.options.className)).map(d => d.range).map(m => [m.startLineNumber, m.startColumn, m.endLineNumber, m.endColumn])); check('marker moves with its line', JSON.stringify(m) === '[[41,1,41,5]]', m); await exact('marker'); }

// --- undo
await start(L(60), [30, 1]); const u0 = (await st()).text; await p.keyboard.type('one'); const u1 = (await st()).text;
await apply(now => 'x\r\n' + now); const u2 = (await st()).text; await apply(now => 'y\r\n' + now); const u3 = (await st()).text; await p.keyboard.type('two'); const u4 = await st();
check('typing goes on where it was', u4.left === 'onetwo', u4.left);
await z(); check('undo 1: the typing after', (await st()).text === u3); await z(); check('undo 2: one apply', (await st()).text === u2); await z(); check('undo 3: the other apply', (await st()).text === u1);
await z(); check('undo 4: the typing before', (await st()).text === u0); for (let i = 0; i < 4; i++) { await p.keyboard.press('Control+y'); await sleep(60); } check('redo all', (await st()).text === u4.text); await exact('undo and redo');

// --- same text, line ends, byte order mark
for (const eol of ['\r\n', '\n']) for (const other of ['\r\n', '\n']) {
  await start(L(60), [30, 5, 32, 3], 20, eol); const a = await st(); const n = await direct(L(60).join(other)); const b = await st();
  check(`same text, editor ${JSON.stringify(eol)}, applied ${JSON.stringify(other)}: no edit`, n === 0 && JSON.stringify(a) === JSON.stringify(b), [n, a.line, b.line]);
  await exact('  same text'); await direct('\uFEFF' + ['new', ...L(60)].join(other)); const c = await st();
  check('  and one line more with a byte order mark', c.text === ['new', ...L(60)].join('\n') && c.sel === a.sel && await p.evaluate(e => monaco.editor.getEditors()[0].getModel().getEOL() === e, eol), c.text.slice(0, 40)); await exact('  byte order mark');
}
for (const [a, b] of [['', 'x\ny'], ['x\ny', ''], ['a\n\n\nb', 'a\n\nb'], ['a\n\nb', 'a\n\n\n\nb'], ['aaa', 'aa'], ['ab', 'abab'], ['x', '\n'], ['a\nb\n', 'a\nb']]) { await start(a, [1, 1]); await direct(b); check(`${JSON.stringify(a)} -> ${JSON.stringify(b)}`, (await st()).text === b, (await st()).text); await exact('  that'); }
{ // random texts of few characters: the result is always the applied text
  const r = await p.evaluate(() => { const e = monaco.editor.getEditors()[0], id = e.getContainerDomNode().id, m = e.getModel(), parts = ['a', 'b', '\n', '\r\n', '\u{1F600}', '\u{1F601}', ' ']; const t = () => Array.from({ length: Math.random() * 12 | 0 }, () => parts[Math.random() * parts.length | 0]).join(''); let f = [];
    for (let i = 0; i < 5000; i++) { const s = t(); e.setPosition(m.getPositionAt(Math.random() * 12 | 0)); window.Playzor.Editor.applyValue(id, s); if (m.getValue(1) !== s.replace(/\r\n/g, '\n')) f.push(s); } return f.length; }); check('5000 random texts', r === 0, r); await exact('5000 random texts'); }

// --- a line monaco has just indented by itself: Enter, then an apply next to it
const block = ['<div>', '    <p>one</p>', '</div>'];
const enter = async (name, change, o = {}) => { for (const eol of ['\r\n', '\n']) {
  const lines = o.lines ?? block, at = lines.indexOf('    <p>one</p>') + 1; await start(lines, [at, 15], undefined, eol); await p.keyboard.press('Enter'); await sleep(80); const a = await st();
  const trim = await p.evaluate(ro => { const e = monaco.editor.getEditors()[0]; e.updateOptions({ readOnly: !!ro }); return e.getModel().getOptions().trimAutoWhitespace; }, o.readOnly);
  await direct(change(a.text)); const b = await st(); const after = await p.evaluate(() => { const e = monaco.editor.getEditors()[0]; e.updateOptions({ readOnly: false }); return e.getModel().getOptions().trimAutoWhitespace; });
  const n = `Enter, ${name}, ${JSON.stringify(eol)}`; check(n, a.caretLine === '    ' && a.col === 5 && b.caretLine === '    ' && b.col === 5 && b.text === change(a.text), [a.caretLine, a.col, b.caretLine, b.col, b.text.slice(0, 80)]); check(n + ': the option is as before', trim === true && after === trim, [trim, after]); await exact(n); } };
const oneUp = t => t.replace('\n    \n', '\n    <new/>\n    \n');
await enter('a line put in right above', oneUp);
await enter('a line put in right below', t => t.replace('\n    \n', '\n    \n    <new/>\n'));
await enter('the line above changed', t => t.replace('<p>one', '<p id="x">one'));
await enter('lines put in above and below', t => 'top\n' + oneUp(t) + '\nend');
await enter('a line put in right above, read only', oneUp, { readOnly: true });
const big = ['<div>', ...Array.from({ length: 700 }, (_, i) => `    <i>${i}</i>`), '    <p>one</p>', ...Array.from({ length: 700 }, (_, i) => `    <b>${i}</b>`), '</div>'];
await enter('all lines around changed (beyond the bound)', t => oneUp(t.replace(/<(\/?)([ib])>/g, '<$1$2$2>')), { lines: big });
await enter('all lines above replaced (beyond the bound)', t => oneUp(t.replace(/<i>(\d+)<\/i>/g, 'x$1y')), { lines: big });
await enter('all lines above replaced, read only (beyond the bound)', t => oneUp(t.replace(/<i>(\d+)<\/i>/g, 'x$1y')), { lines: big, readOnly: true });
{ await start(block, [2, 15]); const r = await p.evaluate(() => { const e = monaco.editor.getEditors()[0], m = e.getModel(), real = m.pushEditOperations; m.pushEditOperations = () => { throw new Error('no'); }; let threw = false; try { window.Playzor.Editor.applyValue(e.getContainerDomNode().id, 'x'); } catch { threw = true; } m.pushEditOperations = real; return [threw, m.getOptions().trimAutoWhitespace]; }); check('an edit that throws leaves the option as it was', r[0] && r[1] === true, r); }
{ const r = await p.evaluate(() => { const e = monaco.editor.getEditors()[0], m = e.getModel(); m.updateOptions({ trimAutoWhitespace: false }); window.Playzor.Editor.applyValue(e.getContainerDomNode().id, 'y'); const v = m.getOptions().trimAutoWhitespace; m.updateOptions({ trimAutoWhitespace: true }); return v; }); check('an option that was off stays off', r === false, r); await exact('option off'); }

// --- a line that shares nothing with what replaces it, and is a million characters shorter
{ await start('', [1, 1]); let error = null; try { await direct('x'.repeat(1000010)); } catch (e) { error = e.message.slice(0, 120); } check('empty text replaced by one line of 1,000,010 characters', !error && (await st()).text.length === 1000010, error); await start('a', [1, 1]); }

// --- the caret's line is there once before and after, but the shortest diff keeps other lines
const move = async (name, a, b, sel, left, selected) => { await start(a, sel, undefined, '\n'); await direct(b.join('\n')); const s = await st(); check(name, s.left === left && s.caretLine === 'TYPED' && s.sel === selected, s); await exact(name); };
await move('reviewer: caret in a line that only seems removed', ['ab', 'ab', '}', 'TYPED', 'ab', 'a'], ['ab', '}', 'ab', 'TYPED', 'a'], [4, 4], 'TYP', '');
await move('caret in a line that moved down', ['TYPED', 'a', 'b', 'c'], ['a', 'b', 'c', 'TYPED'], [1, 3], 'TY', '');
await move('selection in a line that moved down', ['TYPED', 'a', 'b', 'c'], ['a', 'b', 'c', 'TYPED'], [1, 2, 1, 5], 'TYPE', 'YPE');
await move('caret in a line that moved up', ['a', 'b', 'c', 'TYPED'], ['TYPED', 'a', 'b', 'c'], [4, 6], 'TYPED', '');

// --- read only
await start(L(200), [100, 5], 90); await p.evaluate(() => monaco.editor.getEditors()[0].updateOptions({ readOnly: true })); { const a = await st(); await direct('x\n' + L(200).join('\n')); const b = await st();
  check('read only takes the text', b.text === 'x\n' + L(200).join('\n')); check('read only: the seen lines stay', a.first === b.first && b.left === a.left, [a.first, b.first]); await exact('read only'); }
await p.evaluate(() => monaco.editor.getEditors()[0].updateOptions({ readOnly: false }));

// --- an editor that is still loading
{ const r = await p.evaluate(async () => { const d = document.createElement('div'); d.id = 'x1-late'; d.style.cssText = 'width:300px;height:100px'; document.body.append(d); window.Playzor.Editor.applyValue('x1-late', 'late'); const pending = window.Playzor.Editor.getValue('x1-late'); window.Playzor.Editor.create('x1-late', 'start', 'razor', false, 'vs'); for (let i = 0; i < 100; i++) { await new Promise(r => setTimeout(r, 20)); if (window.Playzor.Editor.getValues()['x1-late'] !== undefined) break; } const v = window.Playzor.Editor.getValues()['x1-late']; window.Playzor.Editor.dispose('x1-late'); d.remove(); return [pending, v]; }); check('an editor still loading comes up with the text', r.join() === 'late,late', r); }
check('no page errors', x.errs().length === 0, x.errs()); console.log(bad ? `${bad} FAILED` : 'ALL OK'); await x.done(); process.exitCode = bad ? 1 : 0;
