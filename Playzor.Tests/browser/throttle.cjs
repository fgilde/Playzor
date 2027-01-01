// The compile shortcut: never lost, at most one compile per second. node throttle.cjs [path of a playzor-editor.js]
// The real script in a window of stubs with a clock that only moves when the test says so.
const fs = require('fs'), path = require('path'), vm = require('vm');
const script = process.argv[2] ?? path.join(__dirname, '..', '..', 'Playzor.Blazor.Editor', 'wwwroot', 'js', 'playzor-editor.js');

function load() {
    let now = 1_000_000, ids = 0;
    const timers = new Map(), listeners = new Map(), calls = [], errors = [];
    const window = {
        addEventListener: (type, f) => listeners.set(type, f),
        removeEventListener: type => listeners.delete(type),
        location: { origin: 'http://x' }
    };
    const context = vm.createContext({
        window, require: { config: () => { } },
        Date: class extends Date { constructor(...a) { super(...(a.length ? a : [now])); } static now() { return now; } },
        setTimeout: (f, ms) => { timers.set(++ids, { f, at: now + (ms ?? 0) }); return ids; },
        clearTimeout: id => { timers.delete(id); }
    });
    window.window = window;
    vm.runInContext(fs.readFileSync(script, 'utf8'), context, { filename: script });
    const editor = { invokeMethodAsync: () => { calls.push(now - 1_000_000); } };
    window.Playzor.initialize(editor);
    return {
        calls, errors,
        initialize: () => window.Playzor.initialize(editor),
        dispose: () => window.Playzor.dispose(),
        save: () => listeners.get('keydown')?.({ ctrlKey: true, keyCode: 83, preventDefault() { } }),
        run: () => listeners.get('message')?.({ origin: 'http://x', data: { __playzor: 'run' } }),
        pass(ms) {
            const end = now + ms;
            for (;;) {
                const next = [...timers].filter(([, t]) => t.at <= end).sort((a, b) => a[1].at - b[1].at)[0];
                if (!next) { break; }
                timers.delete(next[0]);
                now = next[1].at;
                try { next[1].f(); } catch (e) { errors.push(e.message); }
            }
            now = end;
        }
    };
}

let failed = 0;
function check(name, x, wanted) {
    const ok = x.calls.join() === wanted.join() && !x.errors.length;
    if (!ok) { failed++; }
    console.log(ok ? 'ok  ' : 'FAIL', name, ok ? '' : `compiles at [${x.calls}], wanted [${wanted}] ${x.errors.join()}`);
}

let x = load();
x.save(); x.pass(5000);
check('a shortcut right after the start compiles at once', x, [0]);

x = load();
x.save(); x.pass(300); x.save(); x.pass(300); x.save(); x.pass(5000);
check('shortcuts inside a second: one at once, one at the end of it', x, [0, 1000]);

x = load();
x.save(); x.pass(300); x.run(); x.pass(5000);
check('the run button of the preview shares that second', x, [0, 1000]);

x = load();
for (let i = 0; i < 30; i++) { x.save(); x.pass(100); }
x.pass(5000);
check('held down for three seconds: never two within one second', x, [0, 1000, 2000, 3000]);

x = load();
x.save(); x.pass(1000); x.save(); x.pass(5000);
check('a second later it runs at once again', x, [0, 1000]);

x = load();
x.save(); x.pass(300); x.save(); x.dispose(); x.pass(5000);
check('a disposed editor does not compile afterwards', x, [0]);

x.initialize(); x.save();
check('the next editor compiles at once', x, [0, 5300]);

console.log(failed ? `${failed} FAILED` : 'ALL OK');
process.exitCode = failed ? 1 : 0;
