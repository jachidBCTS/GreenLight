// Browser test area: 6. builder / 7. build a new workflow from scratch
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page, field } = c;
  note('6. builder');
  await login(page, 'admin@example.org');
  await page.goto(base + '/Builder');
  await page.screenshot({ path: S + '/shots/06-builder-list.png', fullPage: true });
  await page.click('.wf-tile:has-text("Technology Purchase") a.btn');
  await page.waitForSelector('.fld-card');
  await page.click('.fld-card:has-text("Line total"), .fld-card:has-text("Order total")');
  await page.locator('.b-fx-status.ok').first().waitFor({ state: 'attached' });  // checked even while folded under "Advanced"
  check(await page.locator('.bld-inspector .b-maker .b-cond').count() > 0, 'the calculation shows in the plain-language maker');
  await page.screenshot({ path: S + '/shots/07-builder-form.png' });
  await page.click('.bld-tabs button:has-text("Flow")');
  await page.waitForSelector('.fl-node');
  check(await page.locator('.fl-node').count() === 9, '9 flow nodes drawn');
  check(await page.locator('path.fl-edge').count() === 10, '10 edges drawn (' + await page.locator('path.fl-edge').count() + ')');
  await page.locator('.fl-node:has-text("Open purchasing ticket")').click();
  await page.waitForSelector('.bld-inspector .b-lookup select:not([disabled])');
  await page.screenshot({ path: S + '/shots/08-builder-flow.png' });
  await page.click('.bld-tabs button:has-text("Preview")');
  await page.waitForSelector('.bld-preview .sf-form');
  await page.waitForTimeout(500);
  await page.screenshot({ path: S + '/shots/09-builder-preview.png' });
  await page.click('.bld-tabs button:has-text("Settings")');
  await page.screenshot({ path: S + '/shots/10-builder-settings.png' });

  note('7. build a new workflow from scratch');
  await page.goto(base + '/Builder');
  await page.click('[data-open-dialog]');
  await page.fill('#new-name', 'Room Booking');
  await page.click('dialog button.primary');
  await page.waitForSelector('.bld-palette');
  check(await page.locator('.bld-palette .pal-group').count() === 7 && await page.locator('.bld-palette .pal-group[open]').count() === 1, 'the field list is in seven fold-out groups, only the first open');
  const addField = async (type, label) => {
    const item = page.locator(`.bld-palette .pal-item:has(strong:text-is("${type}"))`);
    if (!(await item.isVisible())) await page.locator('.bld-palette .pal-group', { has: page.locator(`.pal-item:has(strong:text-is("${type}"))`) }).locator('summary').click();
    await item.click();
    const input = page.locator('.bld-inspector .b-row').first().locator('input');
    await input.fill(label);
  };
  await addField('Number', 'Hours');
  await addField('Currency', 'Hourly rate');
  await addField('Calculated', 'Cost');
  check(await page.locator('.bld-inspector .mono').first().inputValue() === 'cost', 'key auto-generated from label');
  // The guided calculation maker writes the formula: Multiply Hours × Hourly rate.
  const calcBox = page.locator('.bld-inspector .b-logic').first();
  await calcBox.locator('select[aria-label="Kind of calculation"]').selectOption('mul');
  await calcBox.locator('button:has-text("Pick a value")').click();
  await calcBox.locator('button:has-text("Multiply by another")').click();
  await calcBox.locator('select[aria-label="Value 2"]').selectOption('hourly_rate');
  check(await calcBox.locator('textarea.b-formula').inputValue() === 'hours * hourly_rate', 'the calculation maker writes the formula (Hours × Hourly rate)');
  await page.screenshot({ path: S + '/shots/10b-calc-maker.png' });
  await calcBox.locator('.b-advanced summary').click();
  await page.locator('.bld-inspector textarea.b-formula').first().fill('hours * hourly_rat');
  await page.waitForSelector('.b-fx-status.warn');
  check((await page.locator('.b-fx-status.warn').first().textContent()).includes('hourly_rat'), 'unknown name hint shown');
  await page.locator('.bld-inspector textarea.b-formula').first().fill('hours * (');
  await page.waitForSelector('.b-fx-status.bad');
  check(true, 'syntax error shown live: ' + await page.locator('.b-fx-status.bad').first().textContent());
  await page.click('.bld-actions button:has-text("Publish")');
  await page.waitForSelector('.bld-issues:not([hidden])');
  check((await page.locator('.bld-issues').textContent()).includes('“Cost” formula'), 'publish blocked with issue list');
  await page.locator('.bld-issues .issue').first().click();
  await page.locator('.bld-inspector textarea.b-formula').first().fill('hours * hourly_rate');
  await page.locator('.bld-inspector .b-fx-status.ok').first().waitFor({ state: 'attached' });
  check(await page.locator('.bld-inspector .b-logic').first().locator('select[aria-label="Kind of calculation"]').inputValue() === 'mul', 'a typed formula in a simple shape shows again in the calculation maker');
  // The plain-language rule maker: "Required when Hours is more than 10".
  await page.locator('.fld-card:has-text("Hourly rate")').first().click();
  const req = page.locator('.bld-inspector .b-row:has(> label:text-is("Required when"))');
  await req.locator('button:has-text("Add a condition")').click();
  await req.locator('select[aria-label="Test"]').selectOption('gt');
  await req.locator('input[aria-label="Value"]').fill('10');
  check(await req.locator('textarea.b-formula').inputValue() === 'hours > 10', 'the rule maker writes "Hours is more than 10" as a formula');
  check(await req.locator('.b-advanced').getAttribute('open') === null, 'the formula itself stays folded away under Advanced');
  await req.screenshot({ path: S + '/shots/10c-rule-maker.png' });
  await req.locator('button[aria-label="Remove this condition"]').click();
  check(await req.locator('textarea.b-formula').inputValue() === '', 'removing the condition clears the rule');
  await page.locator('.bld-palette .pal-group:has(summary:has-text("Layout")) summary').click();
  await page.click('.bld-palette .pal-item:has(strong:text-is("Line break"))');
  await page.locator('.bld-inspector label:has-text("Draw a line across") input').check();
  check(await page.locator('.fld-card.selected:has-text("Line break")').count() === 1, 'a line break can be added from the Layout group');
  // Queue #60: an instructions block, always shown as text.
  await page.click('.bld-palette .pal-item:has(strong:text-is("Instructions"))');
  await page.locator('.bld-inspector .b-row:has(> label:text-is("Text")) textarea').fill('Bring your staff ID to the front desk.');
  check(await page.locator('.fld-card.selected:has-text("Bring your staff ID")').count() === 1, 'an instructions block can be added, and its card shows the text');
  // flow: add create-ticket after start
  await page.click('.bld-tabs button:has-text("Flow")');
  await page.locator('.fl-node:has-text("Form submitted")').click();
  await page.click('.bld-palette .pal-item:has(strong:text-is("Create ticket"))');
  await page.locator('.bld-inspector textarea.b-template').first().fill('Room booking: {{TEXT(cost, "C2")}}');
  const edgesBefore = await page.locator('path.fl-edge').count();
  check(edgesBefore === 1, 'start auto-connected to new step (' + edgesBefore + ')');
  // drag-connect create → end
  const port = page.locator('.fl-node:has-text("Create ticket") .fl-port i');
  const end = page.locator('.fl-node:has-text("Done")');
  const pb = await port.boundingBox(); const eb = await end.boundingBox();
  await page.mouse.move(pb.x + pb.width / 2, pb.y + pb.height / 2);
  await page.mouse.down();
  await page.mouse.move(eb.x + 40, eb.y + 20, { steps: 8 });
  await page.mouse.up();
  check(await page.locator('path.fl-edge').count() === 2, 'drag-connected create → end (' + await page.locator('path.fl-edge').count() + ')');
  // drag a node
  const nb = await end.boundingBox();
  await page.mouse.move(nb.x + 60, nb.y + 14); await page.mouse.down(); await page.mouse.move(nb.x + 200, nb.y + 120, { steps: 6 }); await page.mouse.up();
  const nb2 = await page.locator('.fl-node:has-text("Done")').boundingBox();
  check(Math.abs(nb2.x - nb.x - 140) < 12, 'node dragged (' + Math.round(nb2.x - nb.x) + 'px)');
  await page.screenshot({ path: S + '/shots/11-new-flow.png' });
  await page.click('.bld-actions button:has-text("Publish")');
  await page.waitForFunction(() => /Published version/.test(document.querySelector('.toast')?.textContent || ''));
  check((await page.locator('.toast').textContent()).includes('Published version 1'), 'published: ' + await page.locator('.toast').textContent());
  // run it
  await page.goto(base + '/');
  await page.click('.wf-card:has-text("Room Booking")');
  await page.waitForSelector('.sf-form');
  check(await page.locator('.sf-instructions:has-text("Bring your staff ID to the front desk.")').isVisible()
    && await page.locator('.sf-instructions .tip-btn, .sf-instructions [data-tip]').count() === 0, 'the instructions block shows as text on the form, not behind an ⓘ');
  await page.locator('.sf-instructions').screenshot({ path: S + '/shots/11b-instructions-block.png' });
  await field('Hours').locator('input').fill('3');
  await field('Hourly rate').locator('input').fill('12.50');
  await page.waitForFunction(() => document.querySelector('.sf-calc')?.textContent === '37.5');
  check(true, 'new form calculates 37.5');
  await page.click('main button[type=submit]');
  await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}/);
  check((await page.locator('.timeline').textContent()).includes('Room booking: $37.50'), 'ticket subject rendered from formula');
};
