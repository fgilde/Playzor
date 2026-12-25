// Playzor.Editor.applyValue on monaco's real text model. node apply-value.cjs [path of a playzor-editor.js] [seed]
const seed = Number(process.argv[3] ?? Date.now() % 1e9);
const { api, open, apply } = require('./monaco-in-node.cjs')(process.argv[2]);

let state = seed;
const random = n => { // mulberry32
    state = state + 0x6D2B79F5 | 0;
    let t = Math.imul(state ^ state >>> 15, 1 | state);
    t = t + Math.imul(t ^ t >>> 7, 61 | t) ^ t;
    return ((t ^ t >>> 14) >>> 0) % n;
};
let failed = 0;
const check = (name, ok, detail) => { if (!ok) { failed++; } console.log(ok ? 'ok  ' : 'FAIL', name, ok ? '' : detail); };

// before, after, caret or selection, expected caret or selection, and the first visible line, which stays (null: not looked at)
function one(name, before, after, selection, expected, topLine = 1) {
    const editor = open(before, selection);
    editor.topLine = topLine ?? 1;
    apply(after);
    const is = editor.selections[0], got = [is.selectionStartLineNumber, is.selectionStartColumn, is.positionLineNumber, is.positionColumn];
    check(name, editor.getValue() === after && got.join() === expected.join() && (topLine === null || editor.topLine === topLine),
        `text ${editor.getValue() === after ? 'right' : 'wrong'}, caret ${got}, wanted ${expected}, first line ${editor.topLine}, wanted ${topLine}`);
}

// Enter in an indented block, then a change from outside: the indentation monaco gave stays
for (const eol of ['\n', '\r\n']) {
    for (const [name, change, line] of [
        ['a line right above the caret', t => t.replace('    <a/>' + eol, '    <a/>' + eol + '    <new/>' + eol), 4],
        ['a line right below it', t => t.replace(eol + '</div>', eol + '    <new/>' + eol + '</div>'), 3],
        ['a line far above', t => 'top' + eol + t, 4],
        ['the line above changed', t => t.replace('<a/>', '<a b/>'), 3]]) {
        const editor = open(['<div>', '    <a/>', '</div>', 'end'].join(eol), [2, 9, 2, 9]);
        editor.model.pushStackElement();
        editor.model.pushEditOperations(editor.selections, [{ range: new api.Range(2, 9, 2, 9), text: '\n    ', isAutoWhitespaceEdit: true }], () => null);
        editor.selections = [new api.Selection(3, 5, 3, 5)];
        const wanted = change(editor.getValue());
        apply(wanted);
        const caret = editor.selections[0];
        check(`after Enter, ${name} (${JSON.stringify(eol)})`, editor.getValue() === wanted && caret.positionLineNumber === line && caret.positionColumn === 5
            && editor.model.getOptions().trimAutoWhitespace, `${JSON.stringify(editor.getValue())} ${caret}`);
    }
}

one('line end added at the end', 'a\nb', 'a\nb\n', [2, 2, 2, 2], [2, 2, 2, 2]);
one('line end removed at the end', 'a\nb\n', 'a\nb', [3, 1, 3, 1], [2, 2, 2, 2]);
one('text added at the caret', 'a\nb', 'a\nbc', [2, 2, 2, 2], [2, 2, 2, 2]);
one('from empty', '', 'x\ny', [1, 1, 1, 1], [1, 1, 1, 1]);
one('to empty', 'x\ny', '', [2, 2, 2, 2], [1, 1, 1, 1]);
one('last line removed', 'a\nb\nc', 'a\nb', [3, 2, 3, 2], [2, 2, 2, 2]);
one('first line removed', 'a\nb\nc', 'b\nc', [1, 1, 1, 1], [1, 1, 1, 1]);
one('another line changed', 'a\nb', 'A\nb', [2, 1, 2, 1], [2, 1, 2, 1]);
one('a million characters in place of an empty line', 'a\n\nb', 'a\n' + 'x'.repeat(1000002) + '\nb', [2, 1, 2, 1], [2, 1, 2, 1]);
one('a line that only seems removed', 'ab\nab\n}\nTYPED\nab\na', 'ab\n}\nab\nTYPED\na', [4, 3, 4, 3], [4, 3, 4, 3]);

const lines = Array.from({ length: 100 }, (_, i) => 'line ' + (i + 1));
const move = (list, from, to) => { const l = list.slice(); l.splice(to - 1, 0, ...l.splice(from - 1, 1)); return l; };
one('the caret goes along with its line', lines.join('\n'), move(lines, 11, 100).join('\n'), [11, 3, 11, 3], [100, 3, 100, 3]);
one('the view does not go along with its first line', lines.join('\n'), move(lines, 11, 100).join('\n'), [16, 3, 16, 3], [15, 3, 15, 3], 11);
const blank = lines.slice(); blank[20] = '';
one('the only blank line removed, another added far away: not the same line', blank.join('\n'), move(blank, 21, 91).join('\n'), [21, 1, 21, 1], [21, 1, 21, 1]);

// random changes around a line that is there once: the text, the caret in that line, undo and redo
const RUNS = 20000, UNIQUE = 'UNIQUE_typed_line_with_text';
const wrong = { text: 0, caret: 0, undo: 0, redo: 0 };
let example;
const note = (what, ...detail) => { wrong[what]++; example ??= [what, ...detail]; };
for (let i = 0; i < RUNS; i++) {
    const eol = random(2) ? '\n' : '\r\n';
    const before = Array.from({ length: 1 + random(9) }, () => ['', '}', 'a', 'ab', '  }'][random(5)]);
    const at = random(before.length), column = 1 + random(UNIQUE.length + 1), after = [];
    before[at] = UNIQUE;
    const maybeAdd = () => { if (!random(5)) { after.push(['', '}', 'new'][random(3)]); } };
    before.forEach((line, j) => {
        maybeAdd();
        const change = j === at ? 5 : random(6);
        if (change === 0) { return; }
        after.push(change === 1 ? line + 'z' : line);
        maybeAdd();
    });
    const editor = open(before.join(eol), [at + 1, column, at + 1, column]), model = editor.model;
    model.setEOL(eol === '\n' ? 0 : 1); // a text of one line does not say which
    const old = model.getValue(), wanted = after.join(eol);
    try { apply(after.join('\n')); } catch (e) { note('text', before, after, e.message); continue; }
    if (model.getValue() !== wanted) { note('text', before, after, model.getValue()); }
    const caret = editor.selections[0];
    if (model.getLineContent(caret.positionLineNumber) !== UNIQUE || caret.positionColumn !== column) { note('caret', before, after, column, caret.toString()); }
    if (wanted !== old) {
        model.undo(); if (model.getValue() !== old) { note('undo', before, after, model.getValue()); }
        model.redo(); if (model.getValue() !== wanted) { note('redo', before, after, model.getValue()); }
    }
    model.dispose();
}
check(`${RUNS} random changes, seed ${seed}: ${JSON.stringify(wrong)}`, !example, JSON.stringify(example));

// more changes than the diff takes line by line
const many = Array.from({ length: 1500 }, (_, i) => i === 700 ? 'UNIQUE typed' : 'line ' + i);
one('more changes than the bound of the diff', many.join('\n'), ['x', 'y', ...many.map((l, i) => i === 700 || i % 3 ? l : 'changed ' + i)].join('\n'), [701, 5, 701, 5], [703, 5, 703, 5], null);

console.log(failed ? `${failed} FAILED` : 'ALL OK');
process.exitCode = failed ? 1 : 0;
