// The monaco of the package without a browser: its amd bundle over a dom that answers anything with nothing.
// Text model, edits and undo are the real ones; the editor around the model is a stub with a fixed line height.
const fs = require('fs'), path = require('path'), vm = require('vm');
const root = path.join(__dirname, '..', '..', 'Playzor.Blazor.Editor', 'wwwroot');

const stub = () => new Proxy(function () { }, {
    get: (t, k) => k === Symbol.toPrimitive ? () => '' : k === 'length' ? 0 : k === Symbol.iterator ? function* () { } : k in t ? t[k] : (t[k] = stub()),
    set: (t, k, v) => { t[k] = v; return true; },
    apply: () => stub(),
    construct: () => stub()
});
const g = globalThis;
g.self = g; g.window = g; g.document = stub(); g.document.baseURI = 'http://x/'; g.matchMedia = () => stub();
g.location = { href: 'http://x/', search: '', protocol: 'http:' }; g.addEventListener = () => { }; g.requestAnimationFrame = f => setTimeout(f, 0);
for (const name of ['HTMLElement', 'Element', 'Node', 'UIEvent', 'MouseEvent', 'KeyboardEvent']) { g[name] = class { }; }

const defined = new Map(), loaded = new Map();
g.define = (name, dependencies, factory) => { if (typeof name === 'string') { defined.set(name, { dependencies, factory }); } };
g.define.amd = {};
const run = file => vm.runInThisContext(fs.readFileSync(file, 'utf8'), { filename: file });
run(path.join(root, 'lib/monaco-editor/min/vs/editor/editor.main.nls.js'));
run(path.join(root, 'lib/monaco-editor/min/vs/editor/editor.main.js'));

function resolve(from, name) {
    if (name[0] !== '.') { return name; }
    const parts = from.split('/').slice(0, -1);
    for (const part of name.split('/')) { if (part === '..') { parts.pop(); } else if (part !== '.') { parts.push(part); } }
    return parts.join('/');
}
function load(name) {
    if (loaded.has(name)) { return loaded.get(name).exports; }
    const module = { exports: {} };
    loaded.set(name, module);
    if (name.startsWith('vs/css!')) { return module.exports; }
    if (name.startsWith('vs/nls')) {
        return module.exports = { localize: (_, s) => String(s), localize2: (_, s) => ({ value: s }), getConfiguredDefaultLocale: () => undefined };
    }
    const { dependencies, factory } = defined.get(name) ?? (() => { throw new Error('missing module ' + name); })();
    if (typeof factory !== 'function') { return module.exports = factory; }
    const result = factory(...(dependencies || []).map(d => d === 'require' ? x => load(resolve(name, x)) : d === 'exports' ? module.exports : d === 'module' ? module : load(resolve(name, d))));
    return result === undefined ? module.exports : module.exports = result;
}
const api = load('vs/editor/editor.api');
const LINE = 19;

/** Loads the script and gives back `open(text, selection)`: an editor on that text, and `apply(text)`. */
module.exports = function (script = path.join(root, 'js/playzor-editor.js')) {
    let editor;
    g.monaco = {
        ...api, editor: {
            ...api.editor, create: (_, options) => editor = {
                model: options.model, selections: [new api.Selection(1, 1, 1, 1)], top: 0,
                getModel() { return this.model; }, getValue() { return this.model.getValue(); },
                getSelections() { return this.selections; }, setSelections(s) { this.selections = s; },
                getScrollTop() { return this.top; }, setScrollTop(t) { this.top = t; }, getTopForLineNumber: n => (n - 1) * LINE,
                get topLine() { return this.top / LINE + 1; }, set topLine(n) { this.top = (n - 1) * LINE; },
                dispose() { }, getDomNode() { }
            }
        }
    };
    g.require = (_, loadedCallback) => loadedCallback?.();
    g.require.config = () => { };
    g.document.getElementById = () => ({});
    g.Playzor = { assetRoot: '' };
    run(script);
    return {
        api,
        open(text, selection) {
            // what create does after the editor is there (languages, snippets) needs a browser
            editor = null;
            try { g.Playzor.Editor.create('a', text, 'plaintext', false, 'vs'); } catch (e) { if (!editor) { throw e; } }
            editor.selections = [new api.Selection(...selection)];
            return editor;
        },
        apply: text => g.Playzor.Editor.applyValue('a', text)
    };
};
