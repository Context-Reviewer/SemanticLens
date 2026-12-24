// Runs inside a generated SOURCE_BROWSER.html and drives it through its DOM.
// Test-Browser.ps1 injects this file and reads the JSON it leaves behind.
(async () => {
    const results = [];
    const wait = () => new Promise(resolve => setTimeout(resolve, 0));
    const all = (selector, root = document) =>
        [...root.querySelectorAll(selector)];
    const one = selector => document.querySelector(selector);

    async function test(name, action) {
        try {
            await action();
            results.push({name, passed: true, message: ''});
        } catch (error) {
            results.push({name, passed: false, message: String(error)});
        }
    }

    function equal(actual, expected, what = 'value') {
        const [a, b] = [actual, expected].map(x => JSON.stringify(x));
        if (a !== b) throw new Error(`${what}: expected ${b}, found ${a}`);
    }

    const button = (text, root) =>
        all('button', root).find(x => x.textContent === text);

    // Finds the declaration through search and opens its graph.
    async function open(signature) {
        const overlay = one('#dependency-overlay');
        if (!overlay.hidden) button('Close', overlay).click();

        const declaration = data.declarations.find(d =>
            d.Signature.replaceAll('CompletenessAudit.', '') === signature);
        if (!declaration) throw new Error(`No declaration: ${signature}`);

        const search = one('#search');
        search.value = declaration.Signature;
        search.dispatchEvent(new Event('input'));
        const deadline = Date.now() + 3000;
        let item;

        do {
            await new Promise(resolve => setTimeout(resolve, 25));

            item = all('#results .item').find(x =>
                x.querySelector('small')?.textContent ===
                    `Line ${declaration.StartLine}` &&
                x.firstChild?.textContent === declaration.Name);
        } while (!item && Date.now() < deadline);

        if (!item) throw new Error(
            `Not listed after search timeout: ${signature}`);

        item.click();
        button('Open dependency explorer').click();
        await setDepth(1);
        return declaration.SymbolId;
    }

    async function setDepth(value) {
        const depth = one('.dep-toolbar select');
        depth.value = String(value);
        depth.dispatchEvent(new Event('change'));
        await wait();
    }

    async function toggle(kind) {
        const label = all('.dep-toolbar label')
            .find(x => x.textContent === kind);
        label.querySelector('input').click();
        await wait();
    }

    const nodes = () => all('.dep-node').map(x => ({
        id: x.dataset.id,
        label: x.querySelector('text').textContent,
        detail: all('text', x)[1].textContent,
        full: x.querySelector('title').textContent
    }));
    const labels = () => nodes().map(x => x.label).sort();
    const links = () => all('.dep-link').map(x => ({
        from: x.dataset.from,
        to: x.dataset.to,
        kinds: x.dataset.kinds.split(' '),
        lines: all('path', x).length,
        title: x.querySelector('title').textContent
    }));
    const groups = () => all('.dep-group').map(x => x.textContent);
    const kindsShown = () =>
        [...new Set(links().flatMap(x => x.kinds))].sort();

    const before = JSON.stringify(data);

    await test('Labels are qualified by type', async () => {
        await open('ImplicitWorker.Work()');
        const found = labels();
        for (const label of ['ImplicitWorker.Work()', 'IWorker.Work()',
            'Dispatch.ThroughInterface()', 'ImplicitWorker.Finished'])
            if (!found.includes(label))
                throw new Error(`${label} missing from ${found}`);
    });

    await test('External members are qualified by type', async () => {
        await open('ImplicitWorker.Work()');
        equal(labels().includes('Action.Invoke()'), true, labels().join());
    });

    await test('Overloads show parameter types', async () => {
        await open('OverloadCases.Run()');
        equal(nodes().filter(x => x.label === 'OverloadCases.Print')
            .map(x => x.detail).sort(),
            ['Method (int)', 'Method (string)']);
    });

    await test('Unique methods omit parameter types', async () => {
        await open('OverloadCases.Run()');
        equal(nodes().find(x => x.label.startsWith('OverloadCases.Alone')),
            {
                ...nodes().find(x => x.full.includes('Alone')),
                label: 'OverloadCases.Alone()', detail: 'Method'
            });
    });

    await test('Explicit implementations stay distinguishable', async () => {
        await open('IWorker.Work()');
        const found = labels();
        for (const label of
            ['ExplicitWorker.IWorker.Work()', 'ImplicitWorker.Work()'])
            if (!found.includes(label))
                throw new Error(`${label} missing from ${found}`);
    });

    await test('Constructors and operators are readable', async () => {
        await open('Sample<T>.Execute(int)');
        const found = labels();
        for (const label of ['Number.Number()', 'Number.operator +()',
            'Number.implicit operator Number()',
            'Number.explicit operator int()'])
            if (!found.includes(label))
                throw new Error(`${label} missing from ${found}`);
    });

    await test('Lambdas and locals name their owner', async () => {
        await open('AnonymousCases.Outer()');
        const lambda = nodes().find(x => x.label.startsWith('Lambda at'));
        equal(lambda.detail, 'Lambda in AnonymousCases.Outer');
        equal(nodes().find(x => x.label === 'first').detail,
            'Local in AnonymousCases.Outer');
    });

    await test('No two visible symbols look the same', async () => {
        for (const signature of ['Sample<T>.Execute(int)',
            'OverloadCases.Run()', 'IWorker.Work()',
            'IHandler<TMessage>.Handle(TMessage)']) {
            await open(signature);
            const seen = nodes().map(x => `${x.label}|${x.detail}`);
            equal(new Set(seen).size, seen.length, signature);
        }
    });

    await test('Long labels keep the start of the type and the member',
        async () => {
            await open('LongNames.Run(LongNames.IConversion)');
            const found = labels().filter(x => x.includes('\u2026'));
            equal(found.length, 2, 'shortened labels');
            equal(new Set(found).size, 2, 'distinct labels');
            equal(found.every(x => x.length <= 42 &&
                x.endsWith('.TryConvertToScalarValue()')), true);
        });

    await test('Depth one shows only links to the selected symbol',
        async () => {
            const id = await open('ImplicitWorker.Work()');
            equal(links().filter(x => x.from !== id && x.to !== id), []);
            if (links().length < 4) throw new Error('Too few links.');
        });

    await test('Depth two reveals links between neighbors', async () => {
        const id = await open('ImplicitWorker.Work()');
        await setDepth(2);
        const caller = nodes().find(x =>
            x.label === 'Dispatch.ThroughInterface()').id;
        const contract = nodes().find(x => x.label === 'IWorker.Work()').id;
        equal(links().filter(x =>
            x.from === caller && x.to === contract).length, 1);
        equal(links().some(x => x.from === id || x.to === id), true);
    });

    await test('Kinds between two symbols share one link', async () => {
        const id = await open('AnonymousCases.Outer()');
        const local = nodes().find(x => x.label === 'first').id;
        const between = links().filter(x =>
            x.from === id && x.to === local);
        equal(between.length, 1, 'links');
        equal(between[0].kinds, ['Read', 'Write']);
        equal(between[0].lines, 2, 'colored lines');
        equal(between[0].title, 'Read: 1 site\nWrite: 1 site');
    });

    await test('No pair of symbols has duplicate links', async () => {
        await open('Sample<T>.Execute(int)');
        await setDepth(3);
        const pairs = links().map(x => `${x.from}>${x.to}`);
        equal(new Set(pairs).size, pairs.length);
    });

    await test('Aggregation keeps every source site', async () => {
        const id = await open('Sample<T>.Execute(int)');
        const expected =
            data.calls.filter(x =>
                x.CallerId === id || x.TargetId === id).length +
            data.accesses.filter(x =>
                x.ContextId === id || x.SymbolId === id).length +
            data.relationships.filter(x =>
                x.SourceId === id || x.TargetId === id).length +
            data.possibleTargets.filter(x =>
                x.CallerId === id || x.TargetId === id).length +
            data.declarations.filter(x =>
                x.MethodKind === 'AnonymousFunction' &&
                x.ContainingSymbolId === id).length;
        equal(all('.dep-site').length, expected);
    });

    await test('Details are grouped by direction and kind', async () => {
        await open('ImplicitWorker.Work()');
        equal(groups(), ['Outgoing Call (1)', 'Incoming Call (1)',
            'Outgoing Implements (1)', 'Incoming PossibleTarget (1)',
            'Outgoing Read (1)'].sort((a, b) => groups().indexOf(a) -
                groups().indexOf(b)));
    });

    const roots = {
        Call: 'ImplicitWorker.Work()',
        Contains: 'AnonymousCases.Outer()',
        Implements: 'ImplicitWorker.Work()',
        Overrides: 'Square.Move()',
        PossibleTarget: 'ImplicitWorker.Work()'
    };

    for (const [kind, signature] of Object.entries(roots)) {
        await test(`${kind} filter is independent`, async () => {
            await open(signature);
            const initial = kindsShown();
            equal(initial.includes(kind), true, `${kind} shown`);
            await toggle(kind);
            const filtered = kindsShown();
            await toggle(kind);
            equal(filtered, initial.filter(x => x !== kind));
            equal(kindsShown(), initial, 'restored');
        });
    }

    await test('Nodes keep their full signature', async () => {
        const id = await open('OverloadCases.Run()');
        equal(nodes().find(x => x.id === id).full,
            'CompletenessAudit.OverloadCases.Run()');
        equal(nodes().filter(x => x.full.endsWith('.Print(string)')).length,
            1);
    });

    await test('Selecting a node and going back', async () => {
        const id = await open('ImplicitWorker.Work()');
        const target = all('.dep-node').find(x =>
            x.querySelector('text').textContent === 'IWorker.Work()');
        target.dispatchEvent(new MouseEvent('click', {bubbles: true}));
        await wait();
        equal(one('.dep-sidebar p').textContent,
            'CompletenessAudit.IWorker.Work()');
        button('Back').click();
        await wait();
        equal(one('.dep-sidebar p').textContent,
            data.declarations.find(d => d.SymbolId === id).Signature);
    });

    await test('A source site opens its line', async () => {
        await open('OverloadCases.Run()');
        const site = one('.dep-site');
        const [file, line] = site.textContent.split(':');
        site.click();
        await wait();
        equal(one('#dependency-overlay').hidden, true, 'overlay closed');
        equal(document.body.textContent.includes(`${file}:${line}`), true);
    });

    await test('Embedded data is unchanged by exploration', async () => {
        equal(JSON.stringify(data) === before, true);
    });

    await test('No script errors', async () => {
        equal(window.__errors, []);
    });

    const output = document.createElement('pre');
    output.id = 'browser-test-results';
    output.textContent = btoa(unescape(encodeURIComponent(
        JSON.stringify(results))));
    document.body.appendChild(output);
})();
