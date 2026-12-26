(() => {
    const results = [];
    function check(name, ok) {
        results.push({name, passed: Boolean(ok), message: ok ? '' : 'Unexpected UI state'});
    }
    const one = s => document.querySelector(s);
    const text = s => one(s)?.textContent || '';
    const click = s => one(s).click();
    function select(id,value) {
        const el=one('#'+id);
        el.value=value;
        el.dispatchEvent(new Event(id==='search'?'input':'change'));
    }
    function find(query) {
        select('search', query);
        click('#results button');
    }
    try {
        const name=text('#title');
        if(name==='Fixture.catalog') {
            check('Provider diagnostics without build manifest',text('#detail').includes('Partial symbol table') &&
                text('#detail').includes('Only fixture entries available'));
            check('Ambiguity without source',text('#detail').includes('ambiguous') && !text('#detail').includes('null:null'));
            select('search','Entry()');
            const entries=[...document.querySelectorAll('#results button')];
            check('Both providers searchable',entries.length===2);
            entries[0].click();
            if(!text('.item > small').includes('observed')) entries[1].click();
            check('Metadata location',text('#inspector').includes('metadata · table:7') && !one('#code'));
            const location=term=>[...document.querySelectorAll('#detail .row button')].find(b=>b.textContent.includes(term)).click();
            location('binary-relative');
            check('Binary relative address',text('#inspector').includes('image+0x140'));
            location('reconstructed');
            check('Reconstruction not original source',text('#inspector').includes('fixture reconstruction') && !one('#code'));
            check('No inferred or observed edge in confirmed graph',!one('.graph button') && !text('.item').includes('confirmed static'));
            click('.proof');
            check('Multiple evidence providers visible',text('#inspector').includes('independent-reader') &&
                text('#inspector').includes('catalog-reader') && text('#inspector').includes('sample-42 only'));
            click('.item summary');
            check('Candidate stays inferred',text('.item details').includes('Inferred dispatch'));
            click('.possible.entry');
            check('Instruction offset',text('#inspector').includes('instruction-offset · entry+4'));
            find('Endpoint');
            check('No location required',text('#inspector').includes('No declaration') && text('.item').includes('Incoming'));
            find('Entry()');
            click('[data-kind="Registers"]');
            check('Provider-specific relationship kind',text('.item').includes('framework'));
        } else if(name==='Legacy.csproj') {
            find('Classic.Start()');
            check('Schema 1 call graph',text('.graph').includes('Stop'));
            click('.proof');
            check('Schema 1 binding evidence',text('#inspector').includes('roslyn / operation') && !one('#code'));
        } else if(name==='Broken.slnx') {
            check('Partial workspace warning',!one('#notice').hidden && text('#status').includes('Incomplete'));
            check('Compiler diagnostics visible',text('#inspector').includes('CS0121'));
            const issues=[...document.querySelectorAll('#detail .entry')];
            issues.find(b=>b.textContent.includes('ambiguous') && b.textContent.includes('Choose(null)')).click();
            check('Ambiguity displays candidates separately',document.querySelectorAll('#inspector .entry').length===2 &&
                text('#inspector').includes('no confirmed binding'));
            issues.find(b=>b.textContent.includes('MissingCall()')).click();
            check('Unresolved syntax and location',text('#inspector').includes('unresolved') && text('.focus').includes('MissingCall'));
            find('Core.IService.Go()');
            check('Healthy project still navigable',text('.focus').includes('IService'));
        } else if(!one('#notice').hidden && name==='Demo.csproj') {
            check('Imported workspace explains snapshot limits',text('#notice').includes('without source'));
            check('Metadata-only navigation',one('#results button') && !one('#code') && one('.tabs'));
        } else if(name==='Main.slnx') {
            find('App.Entry.Main()');
            check('Workspace search and source',text('h1')==='App.Entry.Main()' && text('.focus').includes('Main()'));
            click('#code .jump .num');
            check('Source line targets',text('#inspector').includes('Targets on line') && one('#inspector .entry'));
            check('Outgoing cross-project graph',text('.graph').includes('Core.csproj'));
            const run=[...document.querySelectorAll('.graph button')].find(b=>b.textContent.startsWith('Run '));
            run.click();
            check('Incoming graph and declaration',text('.graph').includes('App.csproj') && text('.focus').includes('void Run'));
            click('.proof');
            check('Evidence includes binding and variant',text('#inspector').includes('roslyn / operation') && text('#inspector').includes('net10.0'));
            click('.item summary');
            check('Possible dispatch differs from a call',text('.item details').includes('No execution') &&
                text('.item details').includes('Host') && one('.possible.entry'));
            click('.possible.entry');
            check('Dispatch navigation',text('h1').includes('Service.Go'));
            click('[data-kind="Implements"]');
            check('Interface relationship',text('.item').includes('Core.IService.Go()'));
            click('#back');
            check('Back history',text('h1').includes('Core.Runner.Run'));
            click('#forward');
            check('Forward history',text('h1').includes('Service.Go'));
            find('Plugin.Round.Draw()');
            click('[data-kind="Overrides"]');
            check('Override navigation',text('.item').includes('Core.Widget.Draw()'));
            click('.item .link');
            check('Cross-project declaration',text('.focus').includes('virtual void Draw'));
            click('[data-kind="References"]');
            check('Reference links',text('#detail').includes('Incoming · References'));
            select('search','OnlyDebug');
            select('config','Release');
            check('Release excludes Debug member',!one('#results button'));
            select('config','Debug');
            check('Debug includes Debug member',text('#results').includes('OnlyDebug'));
            click('#reset');
            select('search','OnlyWindows');
            select('framework','net10.0');
            check('Framework excludes member',!one('#results button'));
            select('framework','net10.0-windows');
            check('Framework includes member',text('#results').includes('OnlyWindows'));
            select('project','App/App.csproj');
            check('Project filter',!one('#results button'));
            click('#reset');
            select('origin','external');
            find('System.Console.WriteLine()');
            check('External metadata without declaration',text('#inspector').includes('PublicKeyToken') && !one('#code'));
            click('#issues');
            click('#inspector .entry.external');
            check('External dependency drill-down',one('#origin').value==='external' && one('#search').value);
        } else {
            const guard=name==='GuardClauses.sln';
            find(guard?'GuardAgainstDefault.DoesNothingGivenNonDefaultValue()':'BadResultService.ReturnErrorWithMessage(string)');
            check('Real workspace entity search',text('h1').includes(guard?'DoesNothingGiven':'ReturnErrorWithMessage'));
            const target=guard?'Default':'Error';
            const button=[...document.querySelectorAll('.graph button')].find(b=>b.textContent.startsWith(target+' '));
            check('Real outgoing call',button);
            click('.proof');
            check('Real source evidence',text('.focus').includes(target+'(') && text('#inspector').includes('Target · '));
            button.click();
            check('Real destination declaration',text('h1').includes('.'+target) && one('.focus'));
            check('Real incoming call graph',text('.graph').includes(guard?'UnitTests':'Sample.Core'));
            click('#back');
            check('Real navigation history',text('h1').includes(guard?'DoesNothingGiven':'ReturnErrorWithMessage'));
        }
        check('No uncaught errors',window.__errors.length===0);
    } catch(error) {
        results.push({name:'Workspace browser', passed:false, message:error.stack+' '+window.__errors.join(',')});
    }
    const output=document.createElement('pre');
    output.id='browser-test-results';
    output.textContent=btoa(unescape(encodeURIComponent(JSON.stringify(results))));
    document.body.append(output);
})();