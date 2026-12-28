// node --test scripts/demo-browser/   (needs Playwright's Chromium; no demo instance)
//
// The debt list's three refusals (D4) and each layout rule against a small page, measured in a real browser.
const test = require('node:test');
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const path = require('node:path');
const layout = require('./layout-checks');

const entry = (over = {}) => ({ rule: 'R2', route: '/app/incidents*', reason: 'buttons are 36 px', clearedBy: '1.23 PR 3', ...over });
const finding = (over = {}) => ({ rule: 'R2', profile: 'phone', page: '/app/incidents', target: 'button "Save"', detail: '' , ...over });

test('a finding no entry covers fails', () => {
  const { entries } = layout.parseBaseline({ entries: [entry({ route: '/app/names*' })] });
  const { fresh } = layout.classify([finding()], entries, { phone: ['/app/incidents'] });
  assert.equal(fresh.length, 1);
});

test('a covered finding passes, matched by rule, route, profile and target', () => {
  const { entries } = layout.parseBaseline({ entries: [entry({ profile: ['phone', 'tablet-portrait'], target: 'Save' })] });
  const phone = { phone: ['/app/incidents'] };
  assert.deepEqual(layout.classify([finding()], entries, phone), { fresh: [], stale: [] });
  assert.equal(layout.classify([finding({ profile: 'laptop' })], entries, { laptop: ['/app/incidents'] }).fresh.length, 1);
  assert.equal(layout.classify([finding({ target: 'button "Release"' })], entries, phone).fresh.length, 1);
  assert.equal(layout.classify([finding({ rule: 'R3' })], entries, phone).fresh.length, 1);
});

test('an entry that covers nothing at a profile the run checked fails, and not at one it did not', () => {
  const { entries } = layout.parseBaseline({ entries: [entry()] });
  const { stale } = layout.classify([finding()], entries, { phone: ['/app/incidents'], laptop: ['/app/incidents'] });
  assert.deepEqual(stale.map((s) => s.profile), ['laptop']);
  assert.deepEqual(layout.classify([finding()], entries, { phone: ['/app/incidents'] }).stale, []);
});

test('every entry that covers a finding counts it, so a narrow entry under a broad one is not stale', () => {
  const { entries } = layout.parseBaseline({ entries: [entry({ route: '/app/*' }), entry({ target: 'Save' })] });
  assert.deepEqual(layout.classify([finding()], entries, { phone: ['/app/incidents'] }).stale, []);
});

test('an entry for a listed page the run skipped at a profile is not judged there; one for no listed page is', () => {
  const { entries } = layout.parseBaseline({ entries: [entry({ route: '/app/admin/users#edit-user-dialog' }), entry({ route: '/app/gone' })] });
  const crawled = { laptop: ['/app/incidents'] };
  const listed = ['/app/incidents', '/app/admin/users#edit-user-dialog'];
  assert.deepEqual(layout.classify([], entries, crawled, true, listed).stale.map((s) => s.route), ['/app/gone']);
});

test('an entry is not stale where its rule is not checked, nor on a run of some pages only', () => {
  const { entries } = layout.parseBaseline({ entries: [entry({ rule: 'R3' }), entry({ rule: 'R2', route: '/app/names*' })] });
  // R3 is not checked at the desk or the floor; R2 is not checked at the floor.
  const crawled = { desktop: ['/app/names'], floor: ['/app/names'] };
  assert.deepEqual(layout.classify([], entries, crawled).stale.map((s) => `${s.rule} ${s.profile}`), ['R2 desktop']);
  assert.deepEqual(layout.classify([], entries, { phone: ['/app/names'] }, false).stale, []);
});

test('an entry without clearedBy is refused, and so is an unknown rule or profile', () => {
  const { errors } = layout.parseBaseline({
    entries: [
      { rule: 'R2', route: '/app/*', reason: 'x' },
      entry({ clearedBy: 'soon' }),
      entry({ rule: 'R9' }),
      entry({ profile: 'watch' }),
      entry({ reason: '' }),
      entry({ profile: [] }),
      entry({ rule: 'R3', profile: 'desktop' }),
      entry({ profil: 'phone' }),
    ],
  });
  assert.equal(errors.length, 8);
  assert.match(errors[0], /clearedBy/);
  assert.match(errors[1], /clearedBy/);
  assert.match(errors[2], /unknown rule/);
  assert.match(errors[3], /unknown profile/);
  assert.match(errors[4], /no reason/);
  assert.match(errors[5], /empty profile list/);
  assert.match(errors[6], /R3 is not checked at desktop/);
  assert.match(errors[7], /unknown key "profil"/);
  assert.deepEqual(layout.parseBaseline({ entries: [null] }).errors, ['entry 1: not an object']);
  assert.deepEqual(layout.parseBaseline({ entries: [entry()] }).errors, []);
});

test('the debt list in the repository is accepted', () => {
  const { entries, errors } = layout.loadBaseline(path.join(__dirname, 'layout-baseline.json'));
  assert.deepEqual(errors, []);
  assert.ok(entries.length > 0);
});

test('the rules by profile: R1 alone at the floor, R3 only with a touch screen', () => {
  assert.deepEqual(layout.rulesAt('floor'), ['R1']);
  assert.deepEqual(layout.rulesAt('desktop'), ['R1', 'R2', 'R4', 'R5']);
  assert.deepEqual(layout.rulesAt('tablet-portrait'), ['R1', 'R2', 'R3', 'R4', 'R5']);
  assert.throws(() => layout.rulesAt('watch'));
});

test('the profiles are those of D1', () => {
  const sizes = Object.fromEntries(layout.PROFILES.map((p) => [p.name, `${p.width}x${p.height}${p.hasTouch ? ' touch' : ''}`]));
  assert.deepEqual(sizes, {
    desktop: '1280x800', laptop: '1366x768 touch', 'tablet-landscape': '1024x768 touch',
    'tablet-portrait': '768x1024 touch', phone: '390x844 touch',
  });
  assert.deepEqual([layout.FLOOR.width, layout.FLOOR.height], [320, 640]);
});

test.describe('the rules in a browser', () => {
  let browser;
  let page;
  test.before(async () => {
    browser = await chromium.launch();
    page = await (await browser.newContext({ viewport: { width: 400, height: 800 }, hasTouch: true })).newPage();
  });
  test.after(async () => { await browser?.close(); });

  const run = async (html, rules, touch = true) => {
    await page.setContent(`<!doctype html><html><head><style>body{margin:0;font:14px sans-serif}</style></head><body>${html}</body></html>`);
    return page.evaluate(layout.measureInPage, { rules, touch });
  };
  const targets = (found, rule) => found.filter((f) => f.rule === rule).map((f) => f.target);

  test('R1 flags a page that scrolls sideways', async () => {
    assert.deepEqual(targets(await run('<main><div style="width:900px">wide</div></main>', ['R1']), 'R1'), ['document']);
  });

  test('R1 flags a clipped box, and not an ellipsis line or a scroll region', async () => {
    const found = await run(`<main>
      <div id="clip" style="width:200px;overflow:hidden"><div style="width:400px">cut</div></div>
      <div id="dots" style="width:100px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis">a long line of text that is cut with dots</div>
      <div data-layout-scroll role="region" aria-label="Results" tabindex="0" style="width:200px;overflow-x:auto">
        <div id="inner" style="width:150px;overflow:hidden"><div style="width:400px">table</div></div>
      </div>
      <div style="position:absolute;width:1px;height:1px;overflow:hidden"><div style="width:400px">hidden</div></div>
    </main>`, ['R1']);
    assert.deepEqual(targets(found, 'R1'), ['div#clip']);
  });

  test('R1 flags an ellipsis line that cuts off a control, not one that cuts only text (1.23 PR 5)', async () => {
    const found = await run(`<main>
      <div id="text" style="width:100px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis">a long line of text that is cut with dots</div>
      <div id="button" style="width:100px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis">Text <button>Switch off the charge</button></div>
      <div id="fits" style="width:300px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis"><a href="#x">Open</a> and text</div>
    </main>`, ['R1']);
    assert.deepEqual(targets(found, 'R1'), ['div#button']);
  });

  test('R1 leaves out a field whose value is longer than the field', async () => {
    const found = await run('<main><input style="width:60px" value="a value much longer than the field shows"></main>', ['R1']);
    assert.deepEqual(found, []);
  });

  test('a target names the stylesheet class and the label, never a box\'s text', async () => {
    const found = await run('<main><div class="_wrapper_nm8sg_1 other" style="width:100px;overflow:hidden"><div style="width:300px">26-000123 Burglary</div></div></main>', ['R1']);
    assert.deepEqual(targets(found, 'R1'), ['div.wrapper']);
  });

  test('R1 flags a box that scrolls sideways outside a scroll region', async () => {
    const found = await run(`<main><div id="wide" style="width:200px;overflow-x:auto"><div style="width:400px">x</div></div>
      <div style="width:200px;overflow-x:auto"><div style="width:150px">fits</div></div></main>`, ['R1']);
    assert.deepEqual(targets(found, 'R1'), ['div#wide']);
  });

  test('R1 flags a scroll region that is not focusable or not labelled', async () => {
    const found = await run('<main><div id="bare" data-layout-scroll style="width:200px;overflow-x:auto"><div style="width:400px">x</div></div></main>', ['R1']);
    assert.deepEqual(targets(found, 'R1'), ['div#bare']);
  });

  test('R2 at a touch profile: 44 px, a checkbox measured by its label', async () => {
    const found = await run(`<main>
      <button id="small" style="height:36px;width:80px">Save</button>
      <button id="big" style="height:44px;width:80px">Big</button>
      <label id="box" style="display:inline-block;height:44px;width:120px"><span style="position:absolute;width:1px;height:1px;overflow:hidden;clip:rect(0 0 0 0)"><input type="checkbox"></span>Show deleted</label>
      <label id="smallbox" style="display:inline-block;height:20px"><span style="position:absolute;width:1px;height:1px;overflow:hidden;clip:rect(0 0 0 0)"><input type="checkbox"></span>Tiny</label>
    </main>`, ['R2']);
    assert.deepEqual(targets(found, 'R2'), ['button#small "Save"', 'label#smallbox "Tiny"']);
  });

  test('R2 and R3 measure main, the header, the navigation and dialogs, and nothing else', async () => {
    const found = await run(`<header><button id="h" style="height:20px">H</button></header>
      <nav><a id="n" href="#n">Nav</a></nav>
      <main><button id="m" style="height:20px">M</button></main>
      <div id="popover"><button id="p" style="height:20px">P</button><input id="pi" style="font-size:10px"></div>`, ['R2', 'R3']);
    assert.deepEqual(targets(found, 'R2'), ['button#h "H"', 'a#n "Nav"', 'button#m "M"']);
    assert.deepEqual(targets(found, 'R3'), []);
  });

  test('with a modal open, only the dialog is measured', async () => {
    const found = await run(`<main><button id="m" style="height:20px">M</button></main>
      <div role="dialog" aria-modal="true" aria-label="Ask"><button id="d" style="height:20px">D</button></div>`, ['R2']);
    assert.deepEqual(targets(found, 'R2'), ['button#d "D"']);
  });

  test('a React Aria modal, which makes the page inert and is not marked aria-modal, is measured alone', async () => {
    const found = await run(`<div id="root" inert><header><button id="h" style="height:20px">H</button></header>
      <main><button id="m" style="height:20px">M</button><input id="mi" style="font-size:10px"></main></div>
      <div><section role="dialog" aria-label="Edit"><button id="d" style="height:20px">D</button></section></div>`, ['R1', 'R2', 'R3']);
    assert.deepEqual(targets(found, 'R2'), ['button#d "D"']);
    assert.deepEqual(targets(found, 'R3'), []);
  });

  test('R2 at the desk: 24 px', async () => {
    const found = await run('<main><button style="height:36px;width:40px">A</button><button style="height:20px;width:40px">B</button></main>', ['R2'], false);
    assert.deepEqual(targets(found, 'R2'), ['button "B"']);
  });

  test('R2 skips a control clipped to 1 px and a link with text beside it, not a link that stands alone', async () => {
    const found = await run(`<main>
      <div style="position:absolute;width:1px;height:1px;overflow:hidden"><select><option>a</option></select></div>
      <p>See <a href="#x">the report</a> for more.</p>
      <div><a id="alone" href="#y">Incidents</a></div>
      <button disabled style="height:10px">Off</button>
    </main>`, ['R2']);
    assert.deepEqual(targets(found, 'R2'), ['a#alone "Incidents"']);
  });

  test('R2: a row of links is a row of targets; a link in a label\'s sentence is exempt', async () => {
    const found = await run(`<main><div style="display:flex"><a id="one" href="#1">One</a><a id="two" href="#2">Two</a></div>
      <label style="display:block;height:30px"><input type="checkbox" style="width:30px;height:30px"> I accept <a href="#t">the terms</a></label></main>`, ['R2'], false);
    assert.deepEqual(targets(found, 'R2'), ['a#one "One"', 'a#two "Two"']);
  });

  test('R2 measures a linked row and a sortable header', async () => {
    const found = await run(`<main><div role="grid"><div role="row" data-href="/x" id="row" style="height:30px">Row</div>
      <div role="columnheader" aria-sort="none" id="col" style="height:30px">Col</div></div></main>`, ['R2']);
    assert.deepEqual(targets(found, 'R2'), ['div[role=row]#row', 'div[role=columnheader]#col "Col"']);
  });

  test('R1 flags overflow: clip as it does hidden', async () => {
    const found = await run('<main><div id="c" style="width:100px;overflow:clip"><div style="width:300px">x</div></div></main>', ['R1']);
    assert.deepEqual(targets(found, 'R1'), ['div#c']);
  });

  test('R3 flags field text under 16 px at a touch profile, not a checkbox', async () => {
    const found = await run(`<main>
      <input id="small" style="font-size:14px;height:44px"><input id="ok" style="font-size:16px;height:44px">
      <textarea id="area" style="font-size:12px"></textarea><input type="checkbox">
    </main>`, ['R3']);
    assert.deepEqual(targets(found, 'R3'), ['input[type=text]#small', 'textarea#area']);
    assert.deepEqual(await run('<main><input style="font-size:14px"></main>', ['R3'], false), []);
  });

  test('R4: a dialog taller than the viewport fails, one that scrolls its body or keeps its row stuck passes', async () => {
    const tall = `<div role="dialog" aria-modal="true" id="tall" aria-labelledby="t" style="position:fixed;top:0;height:1200px;width:300px">
      <h2 id="t">Tall</h2><div style="height:1100px">body</div><button>OK</button></div>`;
    assert.deepEqual(targets(await run(tall, ['R4']), 'R4'), ['div[role=dialog]#tall "Tall"']);
    const fits = `<div role="dialog" aria-modal="true" style="position:fixed;top:0;max-height:700px;width:300px;display:flex;flex-direction:column">
      <div style="overflow-y:auto;flex:1"><div style="height:1100px">body</div></div><button>OK</button></div>`;
    assert.deepEqual(await run(fits, ['R4']), []);
    // A box that scrolls itself scrolls its buttons away unless its button row is stuck to its bottom edge (1.23 PR 4).
    const scrolls = (row) => `<div role="dialog" aria-modal="true" id="self" aria-label="Self" style="position:fixed;top:0;height:700px;width:300px;overflow-y:auto">
      <div style="height:1100px">body</div><div style="${row}"><button>OK</button></div></div>`;
    assert.deepEqual(targets(await run(scrolls(''), ['R4']), 'R4'), ['div[role=dialog]#self "Self"']);
    assert.deepEqual(await run(scrolls('position:sticky;bottom:0;background:#fff'), ['R4']), []);
    // A wrapper that scrolls the whole dialog keeps it inside the viewport but scrolls its buttons away.
    const wrapper = (footer) => `<div style="position:fixed;top:0;max-height:700px;overflow-y:auto;width:320px">
      <section role="dialog" id="wrapped" aria-label="Wrapped"><div style="height:1100px">body</div>
      <div style="${footer}"><button>OK</button></div></section></div>`;
    assert.deepEqual(targets(await run(wrapper(''), ['R4']), 'R4'), ['section[role=dialog]#wrapped "Wrapped"']);
    assert.deepEqual(await run(wrapper('position:sticky;bottom:0;background:#fff'), ['R4']), []);
  });

  test('R5 counts the header and a stuck box in main, not a sticky sidebar or a dialog overlay', async () => {
    const page_ = (barHeight) => `<div style="display:grid;grid-template-columns:100px 1fr">
      <nav><div style="position:sticky;top:0;height:800px">side</div></nav>
      <div><header style="position:sticky;top:0;height:56px;background:#eee">head</header>
        <main><div style="height:3000px">content</div>
          <div id="bar" style="position:sticky;bottom:0;height:${barHeight}px;background:#ddd">Save</div></main></div></div>`;
    assert.deepEqual(await run(page_(100), ['R5']), []);
    const found = await run(page_(200), ['R5']);
    assert.deepEqual(targets(found, 'R5'), ['frame edges']);
    assert.match(found[0].detail, /256 px of 800/);
    // A sticky aside beside the content, and a lapse warning inside the bar, are not counted.
    const aside = `<div style="display:grid;grid-template-columns:100px 1fr"><nav></nav>
      <div><header style="position:sticky;top:0;height:56px">head</header>
        <main style="display:grid;grid-template-columns:1fr 150px;align-items:start;width:600px"><div style="height:3000px">content</div>
          <aside style="position:sticky;top:56px;height:500px">search first</aside>
          <div style="grid-column:1/3;position:sticky;bottom:0;height:200px"><div data-lapse-warning style="height:120px"><div role="status">lapsing</div></div>Save</div>
        </main></div></div>`;
    assert.deepEqual(await run(aside, ['R5']), []);
    // A sticky box in view at its place in the flow, not at its stuck edge, is not counted; once stuck it is.
    const flow = (before) => `<header style="position:sticky;top:0;height:56px">head</header><main>
      <div style="height:${before}px"></div><div style="height:300px"><div style="position:sticky;top:56px;height:200px">box</div></div>
      <div style="height:1500px"></div></main>`;
    assert.deepEqual(await run(flow(1400), ['R5']), []);
    assert.match((await run(flow(1000), ['R5']))[0].detail, /256 px of 800/);
    // A fixed bar counts wherever it is.
    const fixed = `<header style="position:sticky;top:0;height:56px">head</header><main style="width:400px"><div style="height:3000px"></div>
      <div style="position:fixed;bottom:0;left:0;width:400px;height:200px">bar</div></main>`;
    assert.match((await run(fixed, ['R5']))[0].detail, /256 px of 800/);
    // A page with a dialog open is not measured for R5.
    assert.deepEqual(await run(`${page_(200)}<div role="dialog" style="position:fixed;inset:0">overlay</div>`, ['R5']), []);
  });
});
