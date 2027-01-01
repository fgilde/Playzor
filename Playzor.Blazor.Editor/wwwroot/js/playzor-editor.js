// the assets ship with the package, so every url is resolved below the static web asset root.
// A host that serves monaco from somewhere else can override the paths before this script runs.
window.Playzor = window.Playzor || {};
window.Playzor.assetRoot = window.Playzor.assetRoot || '_content/Playzor.Blazor.Editor';
window.Playzor.snippetUrls = window.Playzor.snippetUrls || {};
window.Playzor.snippetUrls.csharp = window.Playzor.snippetUrls.csharp || `${window.Playzor.assetRoot}/editor/snippets/csharp.json`;
window.Playzor.snippetUrls.markup = window.Playzor.snippetUrls.markup || `${window.Playzor.assetRoot}/editor/snippets/mudblazor.json`;

require.config({ paths: { 'vs': `${window.Playzor.assetRoot}/lib/monaco-editor/min/vs` } });

let _dotNetInstance;

const throttleLastTimeFuncNameMappings = {};
const throttleTrailingTimers = {};

// a panel that was popped out lives in another document, where document.getElementById finds
// nothing. MudExPopoutEvents knows those windows; without it (no popout) this is just document.
function pzById(id) {
    return window.MudExPopoutEvents?.byId(id) ?? document.getElementById(id);
}

function pzQuery(selector) {
    return window.MudExPopoutEvents?.query(selector) ?? document.querySelector(selector);
}

function pzQueryAll(selector) {
    return window.MudExPopoutEvents?.queryAll(selector) ?? [...document.querySelectorAll(selector)];
}

function isScrollAtBottom(containerOrId) {
    if (typeof containerOrId === 'string' || containerOrId instanceof String) {
        containerOrId = pzQuery(containerOrId);
    }
    if (!containerOrId) { return false; }

    // a fraction of a pixel is normal at other zoom levels, an exact hit is not
    return containerOrId.scrollHeight - containerOrId.scrollTop - containerOrId.clientHeight <= 2;
}

function registerLangugageProvider(language) {
    monaco.languages.registerCompletionItemProvider(language, {
        provideCompletionItems: async function (model, position) {
            var textUntilPosition = model.getValueInRange({
                startLineNumber: 1,
                startColumn: 1,
                endLineNumber: position.lineNumber,
                endColumn: position.column,
            });

            const urls = window.Playzor.snippetUrls;
            // inside a razor code block the c# snippets apply, outside them the markup ones
            const inCodeBlock = (textUntilPosition.match(/{/g) || []).length !== (textUntilPosition.match(/}/g) || []).length;
            const url = language !== 'razor' || inCodeBlock ? urls.csharp : urls.markup;
            var data = await fetch(url).then((response) => response.json());

            var word = model.getWordUntilPosition(position);
            var range = {
                startLineNumber: position.lineNumber,
                endLineNumber: position.lineNumber,
                startColumn: word.startColumn,
                endColumn: word.endColumn,
            };

            var response = Object.keys(data).map(key => {
                return {
                    label: data[key].prefix,
                    detail: data[key].description,
                    documentation: data[key].body.join('\n'),
                    insertText: data[key].body.join('\n'),
                    kind: monaco.languages.CompletionItemKind.Snippet,
                    insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
                    range: range
                }
            });
            return {
                suggestions: response,
            };
        },
    });
}

function onKeyDown(e) {
    // the command key of a mac saves as ctrl does elsewhere; with shift or alt it is the browser's
    if ((e.ctrlKey || (e.metaKey && !e.shiftKey && !e.altKey)) && e.keyCode === 83) {
        e.preventDefault();

        if (_dotNetInstance && _dotNetInstance.invokeMethodAsync) {
            throttle(() => _dotNetInstance.invokeMethodAsync('TriggerCompileAsync'), 1000, 'compile');
        }
    }
}

// the preview iframe is a second wasm instance and cannot call our services directly,
// so its run button arrives as a message
function onWindowMessage(e) {
    if (e.origin !== window.location.origin || !e.data || e.data.__playzor !== 'run') { return; }

    if (_dotNetInstance && _dotNetInstance.invokeMethodAsync) {
        throttle(() => _dotNetInstance.invokeMethodAsync('TriggerCompileAsync'), 1000, 'compile');
    }
}

// at most one call per time frame, and none is lost: what comes inside it runs once at its end
function throttle(func, timeFrame, id) {
    if (throttleTrailingTimers[id]) { return; } // that one runs with what is there then

    const run = () => {
        delete throttleTrailingTimers[id];
        throttleLastTimeFuncNameMappings[id] = Date.now();
        func();
    };
    const wait = throttleLastTimeFuncNameMappings[id] + timeFrame - Date.now();
    if (wait > 0) {
        throttleTrailingTimers[id] = setTimeout(run, wait);
    } else {
        run();
    }
}

Object.assign(window.Playzor, {

    initialize: function (dotNetInstance) {
        _dotNetInstance = dotNetInstance;
        throttleLastTimeFuncNameMappings['compile'] = 0;

        window.addEventListener('keydown', onKeyDown);
        window.addEventListener('message', onWindowMessage);
    },
    changeDisplayUrl: function (url) {
        if (!url) { return; }
        window.history.pushState(null, null, url);
    },
    reloadIframe: function (id, newSrc) {
        const iFrame = pzById(id);
        if (!iFrame) { return; }

        // Standard-URL, wenn keine übergeben wurde
        if (!newSrc) {
            newSrc = iFrame.getAttribute('data-base-src') || iFrame.getAttribute('src') || '/user-page';
        }

        // Basis-URL merken (ohne alten Querystring)
        const url = new URL(newSrc, window.location.origin);
        url.searchParams.set('_cb', Date.now().toString()); // Cache-Buster

        const bustedSrc = url.pathname + url.search;

        // Immer komplett neu setzen, damit der Frame wirklich neu lädt
        iFrame.src = '';
        setTimeout(() => {
            iFrame.setAttribute('data-base-src', url.pathname); // Basis-URL merken
            iFrame.src = bustedSrc;
        }, 0);
    },
    prefersDark: function () {
        return window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches;
    },
    // opens a generated html page in a new tab, so an embed snippet can be tried out as it is
    openHtmlInNewTab: function (html) {
        const url = URL.createObjectURL(new Blob([html], { type: 'text/html' }));
        const win = window.open(url, '_blank');
        // the tab keeps the document, the object url can go once it has loaded
        setTimeout(() => URL.revokeObjectURL(url), 60000);
        return !!win;
    },
    dispose: function () {
        _dotNetInstance = null;
        clearTimeout(throttleTrailingTimers['compile']); // nothing left to compile for
        delete throttleTrailingTimers['compile'];
        window.removeEventListener('keydown', onKeyDown);
        window.removeEventListener('message', onWindowMessage);
    }
});

// MudExDockLayout raises no event for a resize, a closed group or a pop-out. The dockview below it has one for every
// change of the layout, and it is raised when a splitter is let go, not while it moves.
window.Playzor.Dock = window.Playzor.Dock || (function () {
    const DELAY = 300; // one report for what belongs together
    const START_LIMIT = 30000; // a dock that is not up by then has no layout events for us
    const _watches = new Map(); // dock id -> function that ends the watch

    // while the window of a popped out panel opens, its group is in no document
    const allPlaced = api => api.groups.every(g => !g.panels.length || g.element.isConnected);

    function unwatch(id) {
        _watches.get(id)?.();
        _watches.delete(id);
    }

    function watch(id, dock, dotNet) {
        unwatch(id);

        let timer = 0, subscription = null, leaving = false;

        const report = () => {
            clearTimeout(timer);
            timer = 0;
            if (dock.containerRef.isConnected) { dotNet.invokeMethodAsync('HandleLayoutChangedAsync', dock.toJSON()).catch(() => { }); }
        };
        const onChange = () => {
            if (leaving) { return; }
            clearTimeout(timer);
            timer = setTimeout(report, DELAY);
        };
        // dockview closes the popped out windows when the page goes, and the page lives on until the next one answers:
        // what the user did is reported now, what happens from here on is not theirs. A page that stays (a download)
        // goes on with the next click or key.
        const onLeave = () => {
            if (timer && subscription) { report(); }
            leaving = true;
        };
        const onStay = () => { leaving = false; };

        // the layout the dock starts with or puts back is no change, nor are the windows it opens for it
        const since = Date.now();
        const start = () => {
            timer = 0;
            if (dock.api && allPlaced(dock.api)) { subscription = dock.api.onDidLayoutChange(onChange); }
            else if (dock.containerRef?.isConnected === false) { return; } // the dock is gone, a new one is watched anew
            else if (Date.now() - since > START_LIMIT) { console.warn(`Playzor: the dock '${id}' did not come up, changes of its layout are not stored.`); }
            else { timer = setTimeout(start, 50); }
        };

        // capture: before the listener of dockview
        window.addEventListener('beforeunload', onLeave, true);
        window.addEventListener('pointerdown', onStay, true);
        window.addEventListener('keydown', onStay, true);
        _watches.set(id, () => {
            clearTimeout(timer);
            subscription?.dispose();
            window.removeEventListener('beforeunload', onLeave, true);
            window.removeEventListener('pointerdown', onStay, true);
            window.removeEventListener('keydown', onStay, true);
        });
        start();
    }

    return { watch, unwatch };
}());

window.Playzor.__providerRegistered = false;
window.Playzor.Editor = window.Playzor.Editor || (function () {
    // one monaco editor + model per id (dock panel); model per file keeps undo/scroll state
    const _editors = new Map();
    const _pending = new Map(); // value set before async create completed
    const _createOptions = new Map(); // what create was called with, so ensure can repeat it

    function _get(id) { return _editors.get(id); }

    function _registerGlobalsOnce() {
        if (window.Playzor.__providerRegistered) { return; }
        monaco.languages.html.razorDefaults.setModeConfiguration({
            completionItems: true,
            diagnostics: true,
            documentFormattingEdits: true,
            documentHighlights: true,
            documentRangeFormattingEdits: true,
        });
        registerLangugageProvider('razor');
        registerLangugageProvider('csharp');
        window.Playzor.__providerRegistered = true;
    }

    function _disposeEditor(id) {
        const ed = _editors.get(id);
        if (ed) {
            try { ed.getModel()?.dispose(); } catch (e) { }
            try { ed.dispose(); } catch (e) { }
            _editors.delete(id);
        }
        _pending.delete(id);
    }

    /**
     * True while the editor still sits in the element it was created in. Moving a panel between
     * windows or rebuilding the layout can leave monaco pointing at dom that is gone, and since
     * blazor only calls create on the first render nothing would ever bring it back.
     */
    function _isHealthy(id) {
        const editor = _editors.get(id);
        const host = pzById(id);
        if (!editor || !host) { return false; }
        const dom = editor.getDomNode?.();
        return !!dom && dom.isConnected && host.contains(dom);
    }

    /**
     * Monaco measures its container when it is created. Created inside a panel that was hidden at
     * the time it stays at that size — a few pixels in a corner — because the container growing
     * later is not something it always notices.
     */
    function _isMissized(id) {
        const editor = _editors.get(id);
        const host = pzById(id);
        const dom = editor?.getDomNode?.();
        if (!dom || !host) { return false; }
        const available = host.getBoundingClientRect();
        return available.width > 0 && Math.abs(available.width - dom.getBoundingClientRect().width) > 2;
    }

    /** The one range of a text that has to change to make it the other: offsets in the text before. */
    function _difference(before, after) {
        const shorter = Math.min(before.length, after.length);
        let start = 0, tail = 0;
        while (start < shorter && before[start] === after[start]) { start++; }
        // no cut between the two halves of a character
        if (start > 0 && /[\uD800-\uDBFF]/.test(before[start - 1])) { start--; }
        while (tail < shorter - start && before[before.length - 1 - tail] === after[after.length - 1 - tail]) { tail++; }
        if (tail > 0 && /[\uDC00-\uDFFF]/.test(before[before.length - tail])) { tail--; }

        return { start: start, end: before.length - tail };
    }

    // ponytail: with more lines added and removed than this (a changed line is both) everything between the first and
    // the last of them is one changed range, and the caret goes to the line most like its own. Up to 5000 lines the
    // diff takes 2 to 6 ms at this bound and about four times as long at twice the bound.
    const _maxChangedLines = 500;

    /**
     * The ranges of lines that differ: lines [start, end) before are [newStart, newEnd) after, counted from 0, in order,
     * with equal lines between them. The shortest way from one text to the other (Myers' greedy algorithm).
     */
    function _changedLines(before, after) {
        const shorter = Math.min(before.length, after.length);
        let head = 0, tail = 0;
        while (head < shorter && before[head] === after[head]) { head++; }
        while (tail < shorter - head && before[before.length - 1 - tail] === after[after.length - 1 - tail]) { tail++; }

        const n = before.length - tail - head, m = after.length - tail - head;
        const whole = [{ start: head, end: head + n, newStart: head, newEnd: head + m }];
        if (n === 0 || m === 0) { return whole; }

        // numbers in place of the lines: equal lines have the same one, and comparing them costs nothing
        const numbers = new Map();
        const numberOf = function (line) {
            if (!numbers.has(line)) { numbers.set(line, numbers.size); }
            return numbers.get(line);
        };
        const old = Int32Array.from({ length: n }, (_, i) => numberOf(before[head + i]));
        const now = Int32Array.from({ length: m }, (_, i) => numberOf(after[head + i]));

        // furthest[k]: how far down the lines before the best way with so many changes gets on diagonal k = x - y
        const zero = _maxChangedLines + 1;
        const furthest = new Int32Array(2 * zero + 1);
        const rounds = []; // furthest as each round found it, from diagonal -(round + 1) on
        for (let round = 0; ; round++) {
            if (round > _maxChangedLines) { return whole; }
            rounds.push(furthest.slice(zero - round - 1, zero + round + 2));
            let done = false;
            for (let k = -round; k <= round && !done; k += 2) {
                const left = furthest[zero + k - 1], right = furthest[zero + k + 1];
                let x = k === -round || (k !== round && left < right) ? right : left + 1;
                while (x < n && x - k < m && old[x] === now[x - k]) { x++; }
                furthest[zero + k] = x;
                done = x >= n && x - k >= m;
            }
            if (done) { break; }
        }

        const changes = [];
        for (let x = n, y = m, round = rounds.length - 1; round > 0; round--) {
            const at = d => rounds[round][d + round + 1];
            const k = x - y;
            const from = k === -round || (k !== round && at(k - 1) < at(k + 1)) ? k + 1 : k - 1;
            x = at(from);
            y = x - from;
            const end = from < k ? x + 1 : x, newEnd = from < k ? y : y + 1;
            const next = changes[changes.length - 1];
            if (next && next.start === head + end && next.newStart === head + newEnd) {
                next.start = head + x;
                next.newStart = head + y;
            } else {
                changes.push({ start: head + x, end: head + end, newStart: head + y, newEnd: head + newEnd });
            }
        }
        return changes.reverse();
    }

    /**
     * Where a place in the text (line and column from 0) is after the changes: with its line, or in what replaced it.
     * With goesAlong also when its line was moved.
     */
    function _placeAfter(before, after, changes, line, column, staysBehind, goesAlong) {
        let shift = 0;
        for (const change of changes) {
            if (line < change.start) { break; }
            if (line >= change.end) { shift = change.newEnd - change.end; continue; }

            // the shortest way may keep other lines than this one; there once before and after, it is the same line,
            // unless it is blank
            const again = goesAlong && before[line].trim() ? after.indexOf(before[line]) : -1;
            if (again >= 0 && after.indexOf(before[line], again + 1) < 0 && before.indexOf(before[line]) === before.lastIndexOf(before[line])) {
                return { line: again, column: column };
            }
            if (change.newStart === change.newEnd) { return { line: change.newStart, column: 0, removed: true }; }

            // the line most like it, of equal ones the nearest
            let best = -Infinity, bestLine = 0, bestPart;
            const same = line - change.start + change.newStart;
            for (let i = change.newStart; i < change.newEnd; i++) {
                const part = _difference(before[line], after[i]);
                const alike = part.start + before[line].length - part.end - Math.abs(after[i].length - before[line].length) / 1e6;
                if (alike > best || (alike === best && Math.abs(i - same) < Math.abs(bestLine - same))) {
                    best = alike; bestLine = i; bestPart = part;
                }
            }
            const longer = after[bestLine].length - before[line].length;
            const inserted = bestPart.start === bestPart.end;
            // what is added at the end of a line, or of a selection, comes after the caret
            const behind = inserted && (staysBehind || column === before[line].length);
            if (column > bestPart.end || (column === bestPart.end && !behind)) { return { line: bestLine, column: column + longer }; }
            return { line: bestLine, column: Math.min(column, bestPart.end + longer) };
        }
        return { line: line + shift, column: column };
    }

    return {
        create: function (id, value, language, readOnly, theme) {
            if (!id) { return; }

            require(['vs/editor/editor.main'], () => {
                const host = pzById(id);
                if (!host) { return; } // panel was closed before monaco finished loading

                // read before dispose: a setValue that arrived while monaco was still
                // loading (late-loaded sample/snippet) lives in _pending, and _disposeEditor clears it
                const pendingValue = _pending.get(id);
                _disposeEditor(id);

                const model = monaco.editor.createModel(pendingValue ?? value ?? '', language || 'razor');
                const editor = monaco.editor.create(host, {
                    model: model,
                    theme: theme,
                    readOnly: readOnly,
                    automaticLayout: true,
                    mouseWheelZoom: true,
                    bracketPairColorization: {
                        enabled: true
                    },
                    minimap: {
                        enabled: false
                    }
                });
                _pending.delete(id);
                _editors.set(id, editor);
                _createOptions.set(id, { language: language || 'razor', readOnly: readOnly, theme: theme });

                _registerGlobalsOnce();
            })
        },
        /** Puts an editor right that a panel move or a hidden panel left behind. */
        ensure: function (id) {
            if (!id) { return; }
            const editor = _editors.get(id);
            if (!editor) { return; } // never created — the create call is still on its way

            if (_isHealthy(id)) {
                if (_isMissized(id)) { try { editor.layout(); } catch (e) { } }
                return;
            }

            const options = _createOptions.get(id);
            if (!options) { return; }
            window.Playzor.Editor.create(id, editor.getValue(), options.language, options.readOnly, options.theme);
        },
        getValue: function (id) {
            return _get(id)?.getValue() ?? _pending.get(id) ?? '';
        },
        getValues: function () {
            const result = {};
            for (const [id, editor] of _editors) { result[id] = editor.getValue(); }
            return result;
        },
        setValue: function (id, value) {
            const editor = _get(id);
            if (editor) {
                editor.setValue(value);
            } else {
                _pending.set(id, value);
            }
        },
        /**
         * A text from outside for an editor the user may be typing in: only the lines that differ are edited, all in
         * one undo step. Caret and selections stay with their text, and the seen lines where they are on screen,
         * whatever changes above or below them.
         */
        applyValue: function (id, value) {
            const editor = _get(id);
            if (!editor) {
                _pending.set(id, value);
                return;
            }

            // the model keeps the line ends it has, also in an edit, so the text is compared with those; a byte order
            // mark is kept out by setValue only, in an edit it would be a character
            const model = editor.getModel();
            const eol = model.getEOL();
            const before = model.getValue().split(eol);
            const after = (value ?? '').replace(/^\uFEFF/, '').split(/\r\n|\r|\n/);
            const changes = _changedLines(before, after);
            if (changes.every(c => c.start === c.end && c.newStart === c.newEnd)) { return; }

            const edits = changes.map(function (c) {
                // whole lines with their line ends; at the end of the text, where the last has none, the one before
                const atEnd = c.end === before.length && c.start > 0;
                const linesOf = (lines, start, end) => lines.slice(start, end).map(line => atEnd ? eol + line : line + eol).join('');
                const isAll = c.end === before.length && !atEnd;
                const old = isAll ? before.join(eol) : linesOf(before, c.start, c.end);
                const text = isAll ? after.join(eol) : linesOf(after, c.newStart, c.newEnd);
                const part = _difference(old, text);
                const base = atEnd ? model.getOffsetAt({ lineNumber: c.start, column: before[c.start - 1].length + 1 })
                    : model.getOffsetAt({ lineNumber: c.start + 1, column: 1 });
                return {
                    range: monaco.Range.fromPositions(model.getPositionAt(base + part.start), model.getPositionAt(base + part.end)),
                    text: text.slice(part.start, text.length - (old.length - part.end))
                };
            });

            // Not left to monaco: a selection would grow by a line put in at its edge, and a caret in a changed line
            // would keep its column only
            const placeAfter = function (line, column, isSelectionEnd) {
                // a selection up to the start of a line ends with the line above
                const above = isSelectionEnd && column === 1 && line > 1;
                const place = _placeAfter(before, after, changes, above ? line - 2 : line - 1, column - 1, isSelectionEnd, true);
                return above ? { lineNumber: place.line + (place.removed ? 1 : 2), column: 1 } : { lineNumber: place.line + 1, column: place.column + 1 };
            };
            const selections = editor.getSelections().map(function (s) {
                const backwards = s.getDirection() === monaco.SelectionDirection.RTL;
                return [placeAfter(s.selectionStartLineNumber, s.selectionStartColumn, !s.isEmpty() && backwards),
                    placeAfter(s.positionLineNumber, s.positionColumn, !s.isEmpty() && !backwards)];
            });

            // the first line that is seen, if only in part
            const scrollTop = editor.getScrollTop();
            let first = 1;
            for (let last = before.length; first < last;) {
                const middle = Math.ceil((first + last) / 2);
                if (editor.getTopForLineNumber(middle) <= scrollTop) { first = middle; } else { last = middle - 1; }
            }
            const firstTop = editor.getTopForLineNumber(first);

            // on the model, not the editor: a read only editor takes no edits. No selections are handed over with it:
            // monaco would scroll to the caret.
            // Monaco takes the indentation it gave to a blank line away with the next edit beside it; the text has to be
            // the applied one, and the user may be about to type there.
            const trims = model.getOptions().trimAutoWhitespace;
            model.updateOptions({ trimAutoWhitespace: false });
            try {
                model.pushStackElement();
                model.pushEditOperations(editor.getSelections(), edits, () => null);
                model.pushStackElement();
            } finally {
                model.updateOptions({ trimAutoWhitespace: trims });
            }
            editor.setSelections(selections.map(places => monaco.Selection.fromPositions(...places.map(p => model.validatePosition(p)))));

            // the view stays where it is when its first line is moved away
            const firstAfter = _placeAfter(before, after, changes, first - 1, 0, false, false).line + 1;
            const moved = editor.getTopForLineNumber(firstAfter) - firstTop;
            if (moved !== 0) { editor.setScrollTop(scrollTop + moved); }
        },
        /** For an editor that is still loading; one that is up keeps what the user typed. */
        setPendingValue: function (id, value) {
            if (!_get(id)) { _pending.set(id, value); }
        },
        setReadOnly: function (id, readOnly) {
            _get(id)?.updateOptions({ readOnly: readOnly });
        },
        focus: function (id) {
            return _get(id)?.focus();
        },
        setLanguage: function (id, language) {
            const editor = _get(id);
            if (editor) {
                monaco.editor.setModelLanguage(editor.getModel(), language);
                const options = _createOptions.get(id);
                if (options) { options.language = language; } // ensure() recreates with these
            }
        },
        setPosition: function (id, line, column) {
            _get(id)?.setPosition({ lineNumber: line, column: column });
        },
        setSelection: function (id, startLineNumber, startColumn, endLineNumber, endColumn) {
            const editor = _get(id);
            if (!editor) { return; }
            editor.setSelection({
                startLineNumber: startLineNumber,
                startColumn: startColumn || 0,
                endLineNumber: endLineNumber || startLineNumber,
                endColumn: endColumn || editor.getModel().getLineMaxColumn(endLineNumber || startLineNumber)
            });
            editor.revealLineInCenter(startLineNumber);
        },
        setTheme: function (theme) {
            if (window.monaco) {
                monaco.editor.setTheme(theme); // monaco themes are global — one call covers all editors
            }
        },
        // markers: [{ line, column, endLine, endColumn, message, severity: 'error'|'warning'|'info' }]
        setMarkers: function (id, markers) {
            const editor = _get(id);
            if (!editor || !window.monaco) { return; }
            const model = editor.getModel();
            if (!model) { return; }

            const severityOf = function (s) {
                if (s === 'error') { return monaco.MarkerSeverity.Error; }
                if (s === 'warning') { return monaco.MarkerSeverity.Warning; }
                return monaco.MarkerSeverity.Info;
            };

            monaco.editor.setModelMarkers(model, 'try-compiler', (markers || []).map(function (m) {
                const line = Math.max(1, Math.min(m.line || 1, model.getLineCount()));
                const endLine = Math.max(line, Math.min(m.endLine || line, model.getLineCount()));
                return {
                    startLineNumber: line,
                    startColumn: m.column > 0 ? m.column : 1,
                    endLineNumber: endLine,
                    endColumn: m.endColumn > 0 ? m.endColumn : model.getLineMaxColumn(endLine),
                    message: m.message || '',
                    severity: severityOf(m.severity)
                };
            }));
        },
        clearMarkers: function (id) {
            const editor = _get(id);
            const model = editor?.getModel();
            if (model && window.monaco) { monaco.editor.setModelMarkers(model, 'try-compiler', []); }
        },
        dispose: function (id) {
            _disposeEditor(id);
        }
    }
}());

window.Playzor.Embed = window.Playzor.Embed || (function () {
    let _observer = null;

    return {
        // lets the hosting page size the iframe to its content (opt-in on the host side)
        initAutoHeight: function () {
            if (window.self === window.top || _observer) { return; }

            const post = function () {
                const height = Math.ceil(document.documentElement.scrollHeight);
                try { parent.postMessage({ __playzor: 'resize', height: height }, '*'); } catch (e) { }
            };

            _observer = new ResizeObserver(post);
            _observer.observe(document.documentElement);
            post();
        }
    };
}());

window.Playzor.Preview = window.Playzor.Preview || (function () {
    let _dotNetRef = null;
    let _listening = false;
    let _lastPreviewLoad = 0;

    window.addEventListener('message', function (e) {
        if (e.origin !== window.location.origin || !e.data || e.data.__playzor !== 'preview-loaded') { return; }
        _lastPreviewLoad = Date.now();
    });

    return {
        // repl -> preview: the iframe reads dark/light from its url on load, so a live
        // toggle has to be pushed in
        pushTheme: function (isDark) {
            pzQueryAll('iframe.playzor-preview-frame').forEach(function (frame) {
                try { frame.contentWindow.postMessage({ __playzor: 'theme', dark: !!isDark }, window.location.origin); } catch (e) { }
            });
        },

        // preview -> repl: run button of the empty preview
        requestRun: function () {
            try { parent.postMessage({ __playzor: 'run' }, window.location.origin); } catch (e) { }
        },

        // true when the preview page announced itself since the given timestamp — the editor uses
        // this to tell a missing preview route from a snippet that simply renders nothing
        loadedSince: function (sinceMs) {
            return _lastPreviewLoad > (sinceMs || 0);
        },

        // loads an address into a preview frame as it is, also one on another origin
        navigate: function (id, src) {
            const frame = pzById(id);
            if (!frame) { return; }
            frame.src = '';
            setTimeout(function () { frame.src = src; }, 0);
        },

        // called inside the iframe
        listen: function (dotNetRef) {
            _dotNetRef = dotNetRef;
            if (_listening) { return; }
            _listening = true;
            window.addEventListener('message', function (e) {
                if (e.origin !== window.location.origin || !e.data || e.data.__playzor !== 'theme') { return; }
                try { _dotNetRef?.invokeMethodAsync('SetDarkMode', !!e.data.dark); } catch (err) { }
            });
        }
    };
}());

window.Playzor.Console = window.Playzor.Console || (function () {
    const MAX_ENTRIES = 2000;
    const FLUSH_MS = 250;

    let _entries = [];
    let _pending = [];
    let _dotNetRef = null;
    let _flushTimer = null;
    let _listening = false;

    function flush() {
        _flushTimer = null;
        if (!_pending.length || !_dotNetRef) { return; }
        const batch = _pending;
        _pending = [];
        _dotNetRef.invokeMethodAsync('OnConsoleBatch', batch).catch(() => { });
    }

    function onMessage(event) {
        if (event.origin !== location.origin) { return; }
        const data = event.data;
        if (!data || data.__playzor !== 'log') { return; }

        const entry = { level: data.level || 'log', text: String(data.text ?? ''), ts: data.ts || Date.now() };
        _entries.push(entry);
        if (_entries.length > MAX_ENTRIES) { _entries = _entries.slice(-MAX_ENTRIES); }

        _pending.push(entry);
        if (!_flushTimer) { _flushTimer = setTimeout(flush, FLUSH_MS); }
    }

    return {
        init: function (dotNetRef) {
            _dotNetRef = dotNetRef;
            if (!_listening) {
                window.addEventListener('message', onMessage);
                _listening = true;
            }
            return _entries;
        },
        getAll: function () { return _entries; },
        clear: function () { _entries = []; _pending = []; },
        dispose: function () {
            _dotNetRef = null;
            if (_flushTimer) { clearTimeout(_flushTimer); _flushTimer = null; }
        },
        isScrollAtBottom: function (selector, threshold) {
            const el = pzQuery(selector);
            if (!el) { return true; }
            return el.scrollHeight - el.scrollTop - el.clientHeight <= (threshold || 40);
        },
        scrollToBottom: function (selector) {
            const el = pzQuery(selector);
            if (el) { el.scrollTop = el.scrollHeight; }
        }
    };
}());

window.Playzor.CodeExecution = window.Playzor.CodeExecution || (function () {
    const UNEXPECTED_ERROR_MESSAGE = 'An unexpected error has occurred. Please try again later or contact the team.';
    const STORAGE_KEY = 'try-usercomponents-dll';

    // Hier halten wir die aktuellen UserComponents in Memory
    let _userComponentsDllBytes = null;
    let _userComponentsDllBase64 = null;

    /**
     * The preview iframe is a second wasm instance and picks the freshly compiled assembly up from
     * session storage. A popout window gets a copy of that storage when it opens and goes its own
     * way afterwards — so a preview living over there would keep booting the assembly of the run
     * before it was popped out. Every window gets its own copy.
     */
    function persistToEveryWindow(base64) {
        if (!base64) return;
        const documents = window.MudExPopoutEvents?.documents() ?? [document];
        for (const doc of documents) {
            try { doc.defaultView.sessionStorage.setItem(STORAGE_KEY, base64); }
            catch (e) { console.warn('Failed to persist user components dll', e); }
        }
    }

    function convertBase64StringToBytes(base64String) {
        const binaryString = window.atob(base64String);

        const bytesCount = binaryString.length;
        const bytes = new Uint8Array(bytesCount);
        for (let i = 0; i < bytesCount; i++) {
            bytes[i] = binaryString.charCodeAt(i);
        }

        return bytes;
    }

    function ensureBase64FromBytes(bytes) {
        if (!bytes || !bytes.length) {
            return null;
        }
        let binary = "";
        const len = bytes.length;
        for (let i = 0; i < len; i++) {
            binary += String.fromCharCode(bytes[i]);
        }
        return window.btoa(binary);
    }

    return {
        updateUserComponentsDll: async function (fileContent) {
            if (!fileContent) {
                return;
            }

            // alter Code aus deinem Beispiel: Pointer → String
            fileContent = typeof fileContent === 'number'
                ? BINDING.conv_string(fileContent)
                : fileContent; // raw pointer → mono string

            let dllBytes;
            let base64String;

            if (typeof fileContent === 'string') {
                base64String = fileContent;
                dllBytes = convertBase64StringToBytes(base64String);
            } else if (fileContent instanceof Uint8Array) {
                dllBytes = fileContent;
                base64String = ensureBase64FromBytes(dllBytes);
            } else {
                alert(UNEXPECTED_ERROR_MESSAGE);
                return;
            }

            if (!(dllBytes instanceof Uint8Array)) {
                alert(UNEXPECTED_ERROR_MESSAGE);
                return;
            }

            _userComponentsDllBytes = dllBytes;
            _userComponentsDllBase64 = base64String;

            persistToEveryWindow(base64String);
        },

        // Wird vom Bootloader (loadBootResource) verwendet
        getUserComponentsDllBytes: function () {
            if (_userComponentsDllBytes && _userComponentsDllBytes.length) {
                return _userComponentsDllBytes;
            }

            try {
                const base64 = _userComponentsDllBase64 || sessionStorage.getItem(STORAGE_KEY);
                if (base64) {
                    _userComponentsDllBase64 = base64;
                    _userComponentsDllBytes = convertBase64StringToBytes(base64);
                    return _userComponentsDllBytes;
                }
            } catch (e) {
                console.warn('Failed to read user components dll from sessionStorage', e);
            }

            return null;
        }
    };
}());
