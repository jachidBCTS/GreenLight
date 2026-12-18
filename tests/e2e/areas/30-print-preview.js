// Browser test area: 13ac. Dec 18 batch: print preview in the builder (queue #133). A page break of the form also
// starts a new printed page, on the request printout and on the builder's print preview of the saved draft.
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

const field = (key, label, type, extra) => Object.assign({ key, label, type }, extra || {});

module.exports = async (c) => {
  const { page, ctx } = c;
  note('13ac. Dec 18 batch: print preview in the builder (#133)');
  await login(page, 'admin@example.org');
  await page.goto(base + '/Builder');
  await page.click('[data-open-dialog]');
  await page.fill('#new-name', 'Field trip pages');
  await page.click('dialog button.primary');
  await page.waitForSelector('.bld-palette');
  const id = Number(page.url().split('/').pop());
  const definition = {
    trigger: { type: 'form' },
    form: { fields: [
      field('first_page', 'About the trip', 'page'),
      field('trip_name', 'Trip', 'text', { required: true }),
      field('trip_date', 'Date', 'date', { width: 'half' }),
      field('bus_count', 'Buses', 'number', { width: 'half' }),
      field('costs_page', 'Costs', 'page', { help: 'What the trip costs.' }),
      field('cost', 'Cost', 'currency'),
      field('sign_page', 'Signatures', 'page'),
      field('teacher_sign', 'Teacher', 'signature'),
    ] },
    flow: {
      nodes: [
        { id: 'start', type: 'start', label: 'Form submitted', x: 150, y: 40 },
        { id: 'end', type: 'end', label: 'Done', x: 150, y: 320 },
      ],
      edges: [{ from: 'start', port: 'next', to: 'end' }],
    },
  };
  const saved = await page.evaluate(async ([id, definition]) => {
    const w = await window.SF.api('GET', '/api/builder/' + id);
    try {
      await window.SF.api('PUT', '/api/builder/' + id, { name: w.name, description: '', category: w.category, color: w.color, definition });
      return 'ok';
    } catch (e) { return e.message; }
  }, [id, definition]);
  check(saved === 'ok', 'the draft with three page breaks saves (' + saved + ')');

  await page.goto(base + '/Builder/Edit/' + id);
  await page.waitForSelector('.bld-actions');
  const [preview] = await Promise.all([ctx.waitForEvent('page'), page.click('.bld-actions button:has-text("Print preview")')]);
  await preview.waitForLoadState();
  check(/\/Builder\/PrintPreview\/\d+/.test(preview.url()), 'the builder\'s "Print preview" button opens the draft\'s print preview in a new tab');
  const pages = await preview.locator('.pf').count();
  check(pages === 3 && await preview.locator('.pf-newpage').count() === 2,
    'the print preview has one printed page per page break; the first page break at the top adds no empty page (' + pages + ')');
  check(await preview.locator('.pf-box.is-blank').count() === 5 && await preview.locator('.pf-field.half').count() === 2,
    'the print preview shows every question as an empty box, side-by-side fields side by side');
  const look = await preview.evaluate(() => {
    const label = getComputedStyle(document.querySelector('.pf-label'));
    const blank = getComputedStyle(document.querySelector('.pf-box.is-blank'));
    return { bold: Number(label.fontWeight) >= 700, top: blank.borderTopWidth, bottom: blank.borderBottomWidth };
  });
  check(look.bold && look.top === '0px' && look.bottom === '1px', 'field names are bold; a blank answer is a line, not a box (#134, ' + JSON.stringify(look) + ')');
  await preview.screenshot({ path: S + '/shots/133-print-preview.png', fullPage: true });
  const pdf = await preview.pdf({ format: 'Letter' });
  const sheets = (pdf.toString('latin1').match(/\/Type\s*\/Page[^s]/g) || []).length;
  check(sheets === 3, 'printed, each page break starts a new sheet of paper (' + sheets + ' sheets)');
  await preview.close();

  // Someone who may not change the workflow cannot open its preview.
  await login(page, 'teacher@example.org');
  const denied = await page.goto(base + '/Builder/PrintPreview/' + id);
  check(denied.status() === 404, 'a teacher cannot open the builder\'s print preview (' + denied.status() + ')');
};
