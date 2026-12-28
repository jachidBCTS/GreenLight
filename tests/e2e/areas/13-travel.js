// Browser test area: 13d. work related travel template (paper look + cost worksheet) / 13d-2. travel stays in the app: teams, business office task, after-the-trip task, reconciliation / 13d-3. field trip with a bus: booked by the Transportation team, no help desk
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const fs = require('fs');
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page, field } = c;
  note('13d. work related travel template (paper look + cost worksheet)');
  await login(page, 'teacher@example.org');
  await page.goto(base + '/Start/5');
  await page.waitForSelector('.sf-form.sf-paper');
  check(await page.locator('.sf-notices li').count() === 4, 'the four notices from the paper form head the travel form');
  await page.waitForFunction(() => [...document.querySelectorAll('.sf-field input')].some((i) => i.value === 'Taylor Teacher'));
  check(true, 'employee name is filled in from the sign-in');
  await page.locator('.sf-option:has-text("Technical Schools")').click();
  await page.waitForFunction(() => document.querySelectorAll('.sf-field select option').length > 3);
  await field('School/Department').locator('select').selectOption({ label: 'Science' });
  // Queue #42: the "Final approval: …" line goes under the box, and the label stays level with the box.
  await page.waitForFunction(() => /Final approval/.test(document.body.textContent), null, { timeout: 5000 }).catch(() => {});
  {
    const dept = field('School/Department');
    const label = await dept.locator('.sf-label').boundingBox();
    const box = await dept.locator('select').boundingBox();
    check(Math.abs((label.y + label.height) - (box.y + box.height)) < 8, 'the department label stays level with its box when the final approver line appears');
  }
  await page.screenshot({ path: S + '/shots/64-department-label.png', clip: await field('School/Department').boundingBox().then((b) => ({ x: b.x - 10, y: b.y - 10, width: b.width + 20, height: b.height + 20 })) });
  // Queue #44: an optional title of the request's own.
  await field('Request title').locator('input').fill('NJ convention – March');
  await field('Meeting/Conference Title').locator('input').fill('NJ Science Convention');
  await field('Location').locator('textarea').fill('Princeton, NJ');
  check((await field('Per diem rates').textContent()).includes('Enter the destination and travel dates'), 'the per diem box asks for the destination and dates first');
  await field('Destination ZIP code').locator('input').fill('08540');
  await field('From date').locator('input').fill('2027-03-10');
  await field('To date').locator('input').fill('2027-03-09');
  await page.waitForFunction(() => /Princeton/.test([...document.querySelectorAll('.sf-perdiem')].map((e) => e.textContent).join('')), null, { timeout: 8000 }).catch(() => {});
  const gsaBox = await field('Per diem rates').textContent();
  check(gsaBox.includes('Princeton') && gsaBox.includes('$74.00 a day') && gsaBox.includes('$55.50 on the first and last day') && gsaBox.includes('up to $165.00 a night'),
    'the GSA rates for the ZIP code and dates appear on the form (' + gsaBox.replace(/\s+/g, ' ') + ')');
  await page.screenshot({ path: S + '/shots/62-gsa-rates.png', fullPage: true });
  await page.locator('.sf-option:has-text("Sponsor")').click();
  await page.click('.sf-form button:has-text("Next")');
  await page.waitForSelector('.sf-banner:not([hidden])');
  check((await field('To date').locator('.sf-error').textContent()).includes('before the start date') && await field('Name of Sponsor').isVisible(), 'page one is checked before the worksheet opens');
  await field('To date').locator('input').fill('2027-03-12');
  await field('Name of Sponsor').locator('input').fill('NJ Science Teachers Association');
  await page.locator('.sf-field:has(> .sf-label:has-text("a.")) input').fill('New lab standards');
  await page.click('.sf-form button:has-text("Next")');
  await page.waitForSelector('.ws:visible');
  check(await page.locator('.ws-row').count() === 19, 'the cost worksheet has the paper form\'s rows (plus the meal tick box)');
  {
    // Queue #64: the conference-hotel tick box is on the "5. Lodging" line, the nights and rate right under it.
    const order = await page.locator('.ws-row').evaluateAll((rows) => rows.map((r) => r.textContent));
    const lodging = order.findIndex((t) => t.includes('5.') && t.includes('Lodging'));
    check(lodging > 0 && order[lodging].includes('My hotel is the conference hotel') && order[lodging + 1].includes('# of Nights at Hotel'), 'the conference hotel tick box is on the Lodging line');
  }
  check((await page.locator('[aria-label="Lodging: rooms"]').inputValue()) === '1', 'rooms and persons start at 1 as on the paper form');
  // Queue #63: per staff member, so persons and rooms stay 1; full meeting days = trip days - 2 (Mar 10-12: 3 days, 1 full day).
  check(await page.locator('[aria-label="Lodging: rooms"]').evaluate((el) => el.readOnly || el.disabled)
    && await page.locator('[aria-label="Meals, first day: persons"]').evaluate((el) => el.readOnly || el.disabled), 'persons and rooms cannot be changed');
  check((await page.locator('output[aria-label="Meals, full days: number of days"]').textContent()) === '1', 'full meeting days are worked out from the dates (got ' + await page.locator('output[aria-label="Meals, full days: number of days"]').textContent() + ')');
  check(await page.getByLabel('Claiming a meal allowance').isChecked(), 'meals are claimed by default and can be unticked');
  await page.fill('[aria-label="Mileage: miles"]', '120');
  check(await page.locator('input[aria-label="Mileage: rate per mile"]').count() === 0 && (await page.locator('output[aria-label="Mileage: rate per mile"]').textContent()).includes('0.47'), 'the mileage rate is fixed, not typed in');
  await page.fill('[aria-label="Lodging: nights"]', '2');
  check((await page.locator('output[aria-label="Meals, full days: rate per day"]').textContent()) === '$74.00', 'the meal rates on the worksheet come from GSA');
  check((await page.locator('output[aria-label="Per diem hotel limit a night"]').textContent()) === '$165.00', 'the GSA hotel limit is shown in the lodging row');
  await page.fill('[aria-label="Lodging: rate per night"]', '189');
  await page.click('.sf-form button[type=submit]');
  await page.waitForSelector('.sf-banner:not([hidden])');
  check((await page.locator('.ws .sf-error:not([hidden])').allTextContents()).some((t) => t.includes('more than the per diem hotel limit')), 'a hotel rate above the GSA limit is refused');
  await page.screenshot({ path: S + '/shots/63-gsa-cap.png', fullPage: true });
  await page.fill('[aria-label="Lodging: rate per night"]', '160');
  await page.fill('[aria-label="Miscellaneous expenses"]', '30');
  await page.fill('[aria-label="Registration/meeting fee"]', '250');
  await page.keyboard.press('Tab');
  await page.waitForFunction(() => document.querySelector('.ws-row.is-sum output')?.textContent === '$841.40', null, { timeout: 5000 }).catch(() => {});
  check((await page.locator('.ws-row.is-sum output').textContent()) === '$841.40', 'the worksheet adds itself up (got ' + await page.locator('.ws-row.is-sum output').textContent() + ')');
  await page.screenshot({ path: S + '/shots/45-travel-worksheet.png', fullPage: true });
  await page.click('.sf-form button[type=submit]');
  await page.waitForSelector('.sf-banner:not([hidden])');
  check((await page.locator('.ws .sf-error:not([hidden])').first().textContent()).includes('required'), 'miscellaneous expenses must say what they are for');
  await page.fill('[aria-label="Miscellaneous expenses: what for"]', 'Poster printing');
  await page.click('.sf-form button[type=submit]');
  await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}/);
  const travelUrl = page.url();
  const travelAnswers = await page.locator('.answers').textContent();
  check(travelAnswers.includes('$841.40') && travelAnswers.includes('Poster printing') && !travelAnswers.includes('Estimated Cost Worksheet'), 'the request shows the worksheet answers and the total');
  check((await page.locator('.timeline').textContent()).includes('Final approval — Science'), 'it goes to the department head first');
  check((await page.locator('.req-title-line').textContent()) === 'NJ convention – March', 'the request page shows its own title');
  await login(page, 'admin@example.org');
  await page.goto(base + '/Admin/Rates');
  // Queue #41: international rates. A development site starts with a few example places.
  check((await page.locator('#foreign summary').textContent()).includes('8 places in 4 countries'), 'the international per diem rates are listed with how many places are loaded');
  await page.locator('#foreign summary').click();
  await page.setInputFiles('#f-file', { name: 'one-country.csv', mimeType: 'text/csv', buffer: Buffer.from('Country,Post,Season Begin,Season End,Lodging,M&IE\nFRANCE,Paris,01/01,12/31,300,150\n') });
  await page.click('#foreign button:has-text("Upload rates")');
  await page.waitForSelector('.flash.bad');
  check((await page.locator('.flash.bad').textContent()).includes('only 1 country') && (await page.locator('#foreign summary').textContent()).includes('8 places'), 'a file with only one country is refused and nothing changes');
  await page.locator('#foreign summary').click();
  await page.screenshot({ path: S + '/shots/65-international-rates.png', fullPage: true });
  await page.goto(base + '/Admin/Rates');
  check(await page.locator('.table tbody tr').count() === 3 && await page.locator('tr:has(code:text-is("rates.gsa_standard_meals"))').count() === 1, 'admins keep the mileage rate and the GSA fallback rates');
  const mileageRow = page.locator('tr:has(code:text-is("rates.mileage"))');
  await mileageRow.locator('input[name=value]').fill('abc');
  await mileageRow.locator('button:has-text("Save")').click();
  await page.waitForSelector('.flash.bad');
  await page.locator('tr:has(code:text-is("rates.mileage")) input[name=value]').fill('0.70');
  await page.locator('tr:has(code:text-is("rates.mileage")) button:has-text("Save")').click();
  await page.waitForSelector('.flash.ok');
  await page.screenshot({ path: S + '/shots/48-rates.png', fullPage: true });
  page.once('dialog', (d) => d.accept());
  await page.locator('tr:has(code:text-is("rates.mileage")) button:has-text("Remove")').click();
  await page.waitForSelector('.flash.bad');
  check((await page.locator('.flash.bad').textContent()).includes('Request for Work Related Travel'), 'a rate a form uses cannot be removed');
  await page.goto(travelUrl);
  check((await page.locator('.answers').textContent()).includes('$841.40'), 'a request already submitted keeps the rate it was submitted with');
  await login(page, 'teacher@example.org');
  await page.goto(base + '/Start/5');
  await page.waitForSelector('.sf-form.sf-paper');
  await page.waitForFunction(() => document.querySelector('output[aria-label="Mileage: rate per mile"]')?.textContent.includes('0.7'), null, { timeout: 8000 }).catch(() => {});
  check((await page.locator('output[aria-label="Mileage: rate per mile"]').textContent()).includes('0.7'), 'new requests use the new rate');
  // Queue #41: a trip outside the US uses the State Department's rates for the city.
  await page.locator('.sf-option:has-text("Outside the US")').click();
  await page.waitForSelector('input[placeholder="e.g. Paris, France"]');
  check(!(await field('Destination ZIP code').isVisible()), 'the ZIP code box makes way for the city and country');
  await page.locator('input[placeholder="e.g. Paris, France"]').pressSequentially('par', { delay: 30 });
  await page.waitForSelector('.sf-suggest-item:has-text("Paris, France")', { timeout: 5000 }).catch(() => {});
  await page.screenshot({ path: S + '/shots/66-foreign-suggest.png' });
  await page.locator('.sf-suggest-item:has-text("Paris, France")').click();
  await field('From date').locator('input').fill('2027-03-30');
  await field('To date').locator('input').fill('2027-04-02');
  await page.keyboard.press('Tab');
  await page.waitForFunction(() => /Paris, France[\s\S]*\$160\.00/.test([...document.querySelectorAll('.sf-perdiem')].map((e) => e.textContent).join('')), null, { timeout: 8000 }).catch(() => {});
  const foreignBox = await field('Per diem rates').textContent();
  check(foreignBox.includes('Paris, France') && foreignBox.includes('up to $160.00 a day') && foreignBox.includes('up to $380.00 a night') && foreignBox.includes('State Department'),
    'the State Department rates for the city and dates appear on the form (' + foreignBox.replace(/\s+/g, ' ') + ')');
  await page.screenshot({ path: S + '/shots/67-foreign-rates.png', fullPage: true });
  await page.setViewportSize({ width: 390, height: 800 });
  await page.goto(base + '/Start/5');
  await page.waitForSelector('.sf-form.sf-paper');
  const travelOverflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
  check(travelOverflow <= 0, 'no horizontal overflow on phone: travel form (' + travelOverflow + ')');
  await page.screenshot({ path: S + '/shots/46-mobile-travel.png', fullPage: true });
  await page.setViewportSize({ width: 1360, height: 900 });
  await login(page, 'admin@example.org');
  await page.goto(base + '/Admin/Audit');
  check((await page.locator('.table tbody').textContent()).includes('Changed from 0.47 to 0.70'), 'rate changes are in the audit log');
  await page.goto(base + '/Builder/Edit/5');
  await page.waitForSelector('.fld-card');
  await page.locator('.fld-card:has-text("Worksheet"):not(:has-text("Page break"))').first().click();
  check((await page.locator('.bld-inspector textarea').first().inputValue()).includes('| Lodging |'), 'a builder can edit the worksheet rows');
  await page.screenshot({ path: S + '/shots/47-builder-worksheet.png' });

  note('13d-2. travel stays in the app: teams, business office task, after-the-trip task, reconciliation');
  const approveAs = async (who) => { await login(page, who); await page.goto(travelUrl); await page.click('button[name=decision][value=approve]'); await page.waitForSelector('.flash.ok'); };
  await approveAs('principal@example.org');   // department head
  await approveAs('builder@example.org');     // central office administrator (Technical Schools team)
  await approveAs('admin@example.org');       // business administrator
  await approveAs('principal@example.org');   // superintendent
  check((await page.locator('.page-head .pill').textContent()) === 'Waiting on a task', 'after the approvals the request waits on the business office, not on a help desk ticket');
  check(await page.locator('.task-box').count() === 0 && (await page.locator('.timeline').textContent()).includes('waiting for admin@example.org'), 'someone outside the team sees who it is waiting on, not the task');
  const travelStops = await page.locator('.train-track > li').count();
  const travelHere = await page.locator('.train-stop.is-current').textContent();
  check(travelStops === 9 && travelHere.includes('Business office: budget, PO and Board approval') && travelHere.includes('Stop 6 of 9'),
    'the travel request shows all nine stops, here at the business office (' + travelStops + ')');
  check((await page.locator('.train-stop.is-upcoming').allTextContents()).some((t) => t.includes('After the trip')), 'stops still to come are listed');
  await page.screenshot({ path: S + '/shots/59-train-track.png' });
  check(!(await page.locator('.timeline').textContent()).includes('Freshservice'), 'no ticket is created for travel');

  await login(page, 'admin@example.org');
  check((await page.locator('.sidebar a[href="/Approvals"] .badge').count()) === 1, 'the business office member sees the task in their inbox count');
  await page.goto(travelUrl);
  await page.waitForSelector('.task-box .sf-form');
  check((await page.locator('.task-box').textContent()).includes('needs Board of Education approval'), 'the task explains that Board approval is needed');
  await page.click('.task-box button[type=submit]');
  await page.waitForSelector('.task-box .sf-banner:not([hidden])');
  check(await field('Board of Education approval date').isHidden(), 'the Board date is only asked once the Board has approved');
  await field('Confirmed Budget Acct. #').locator('input').fill('11-000-223');
  await field('PO # issued').locator('input').fill('PO-7781');
  await page.locator('.task-box .sf-option').first().click();
  await field('Board of Education approval date').waitFor({ state: 'visible' });
  await field('Board of Education approval date').locator('input').fill('2027-02-20');
  await page.screenshot({ path: S + '/shots/52-office-task.png', fullPage: true });
  await page.click('.task-box button[type=submit]');
  await page.waitForFunction(() => /After the trip/.test(document.querySelector('.timeline')?.textContent || ''), null, { timeout: 10000 });
  const afterOffice = await page.locator('.answers').textContent();
  check(afterOffice.includes('PO-7781') && afterOffice.includes('Feb 20, 2027') && afterOffice.includes('Completed by admin@example.org'), 'what the business office recorded is on the request');

  await login(page, 'teacher@example.org');
  await page.goto(base + '/Notifications');
  check((await page.locator('body').textContent()).includes('Travel approved: NJ Science Convention'), 'the employee is told the travel is approved');
  await page.goto(travelUrl);
  await page.waitForSelector('.task-box .sf-form');
  check((await page.locator('.task-box h2').textContent()).includes('After the trip'), 'the employee gets the after-the-trip task on the same request');
  check((await page.locator('.task-box .pill').textContent()).includes('Due Friday, Apr 2, 2027'), 'the task shows its due date: 3 weeks after the return date');
  fs.writeFileSync(S + '/receipt.txt', 'Hotel receipt: $378.00\n');
  fs.writeFileSync(S + '/pd-report.txt', 'Professional development report\n');
  await field('Actual total cost').locator('input').fill('690.25');
  await page.locator('.task-box input[type=file]').nth(0).setInputFiles(S + '/receipt.txt');
  await page.waitForFunction(() => document.querySelectorAll('.task-box .sf-attach li, .task-box .sf-file').length >= 1 || /receipt\.txt/.test(document.querySelector('.task-box').textContent));
  await page.click('.task-box button[type=submit]');
  await page.waitForSelector('.task-box .sf-banner:not([hidden])');
  check((await field('Professional Development Report').locator('.sf-error:not([hidden])').first().textContent()).includes('required'), 'the report is required before the task can be completed');
  await page.locator('.task-box input[type=file]').nth(1).setInputFiles(S + '/pd-report.txt');
  await page.waitForFunction(() => /pd-report\.txt/.test(document.querySelector('.task-box').textContent));
  await page.click('.task-box button[type=submit]');
  await page.waitForFunction(() => !document.querySelector('.task-box'), null, { timeout: 10000 });
  check((await page.locator('.answers a:has-text("receipt.txt")').count()) === 1 && (await page.locator('.answers').textContent()).includes('$690.25'), 'receipts and actual cost are added to the request');

  await login(page, 'admin@example.org');
  await page.goto(travelUrl);
  await page.waitForSelector('.task-box .sf-form');
  check((await page.locator('.task-box').textContent()).includes('Actual: $690.25'), 'the business office is asked to reconcile, with estimate and actual');
  // All the request's files in one download.
  const zip = await page.evaluate(async (url) => { const r = await fetch(url); const b = new Uint8Array(await r.arrayBuffer()); return [r.status, r.headers.get('content-type'), r.headers.get('content-disposition') || '', b[0], b[1]]; },
    await page.locator('a:has-text("Download all files")').getAttribute('href'));
  check(zip[0] === 200 && zip[1] === 'application/zip' && zip[2].includes('request-') && zip[3] === 0x50 && zip[4] === 0x4b, 'the request\'s files download as one .zip (' + zip.slice(0, 3).join(' ') + ')');
  // Not right yet: back to the employee's "after the trip" step.
  await page.click('.task-box summary:has-text("Send back for changes")');
  check((await page.locator('.task-box details[open]').textContent()).includes('“After the trip: actual costs and receipts” step'), 'the business office is told where a send-back goes');
  await page.fill('.task-box details[open] textarea', 'The hotel receipt shows a different total.');
  await page.click('.task-box details[open] button:has-text("Send back")');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.timeline').textContent()).includes('Sent back to “After the trip: actual costs and receipts”'), 'the reconciliation task can be sent back to the employee');
  await login(page, 'teacher@example.org');
  await page.goto(travelUrl);
  await page.waitForSelector('.task-box .sf-form');
  check((await page.locator('.task-box').textContent()).includes('Sent back by Avery Admin: The hotel receipt shows a different total.'), 'the employee sees why it came back');
  await page.waitForFunction(() => [...document.querySelectorAll('.task-box input')].some((i) => i.value === '690.25'));
  check(true, 'the task is filled with what they entered before');
  await field('Actual total cost').locator('input').fill('702.10');
  await field('Actual total cost').locator('.sf-was:not([hidden])').waitFor();
  check((await field('Actual total cost').locator('.sf-was').textContent()) === 'Was: $690.25', 'the changed amount shows what it was');
  await page.screenshot({ path: S + '/shots/57-task-sent-back.png', fullPage: true });
  await page.click('.task-box button[type=submit]');
  await page.waitForFunction(() => !document.querySelector('.task-box'), null, { timeout: 10000 });
  check((await page.locator('.answers dt:has-text("Actual total cost") .edit-badge').textContent()).includes('was: $690.25'), 'the request marks the corrected amount');
  await login(page, 'admin@example.org');
  await page.goto(travelUrl);
  await page.waitForSelector('.task-box .sf-form');
  check((await page.locator('.task-box').textContent()).includes('Actual: $702.10'), 'reconciliation comes back to the business office with the corrected amount');
  await field('Amount to reimburse').locator('input').fill('690.25');
  await page.click('.task-box button[type=submit]');
  await page.waitForFunction(() => document.querySelector('.page-head .pill')?.textContent === 'Completed', null, { timeout: 10000 });
  check(await page.locator('.answers dt:has-text("Amount to reimburse") .edit-badge').count() === 0, 'a task done for the first time is not marked as edited');
  check(true, 'reconciliation completes the request');
  await page.screenshot({ path: S + '/shots/53-travel-complete.png', fullPage: true });
  // #103: the printout lays the answers out like the form.
  await page.goto(travelUrl.replace('/Detail/', '/Print/'));
  const sheetCells = await page.locator('.pf-ws .pf-cell').allTextContents();
  check(await page.locator('.pf-section').count() > 0 && await page.locator('.pf-field.half').count() > 0 && sheetCells.some((c) => c.includes('$')),
    'the travel printout has the form\'s sections, side-by-side fields and the worksheet with its amounts (#103)');
  check(await page.locator('.answers').count() === 0, 'the printout no longer uses the plain answer list (#103)');
  check(await page.locator('.pf-newpage:has(.pf-section h3:has-text("Estimated Cost Worksheet"))').count() === 1,
    'the travel form\'s page break starts a new printed page on the printout (#133)');
  check(await page.evaluate(() => [...document.querySelectorAll('.pf-box:not(.is-blank)')].every((b) => getComputedStyle(b).borderTopWidth === '0px'
    && getComputedStyle(b).borderBottomWidth === '0px')), 'the printout\'s answers have no border around them (#134)');
  await page.screenshot({ path: S + '/shots/103-travel-print.png', fullPage: true });
  await page.emulateMedia({ media: 'print' });
  await page.screenshot({ path: S + '/shots/103b-travel-print-paper.png', fullPage: true });
  await page.emulateMedia({ media: 'screen' });

  await page.goto(base + '/Admin/Teams');
  check(await page.locator('details.team-card').count() === 7 && await page.locator('details.team-card[open]').count() === 0 && (await page.locator('body').textContent()).includes('used by Request for Work Related Travel'), 'admins manage the starter teams in one place, each folded until opened');
  const superTeam = page.locator('details.team-card:has(.team-name:text-is("Superintendent"))');
  await superTeam.locator('summary').click();
  await superTeam.locator('textarea').fill('not-an-email');
  await superTeam.locator('button:has-text("Save")').click();
  await page.waitForSelector('.flash.bad');
  check(await page.locator('details.team-card[open] .team-name').textContent() === 'Superintendent', 'the team just saved stays open after the page reloads');
  page.once('dialog', (d) => d.accept());
  await page.locator('details.team-card:has(.team-name:text-is("Superintendent")) button:has-text("Remove")').click();
  await page.waitForSelector('.flash.bad');
  check((await page.locator('.flash.bad').textContent()).includes('Request for Work Related Travel'), 'a team a workflow uses cannot be removed');
  await page.screenshot({ path: S + '/shots/54-teams.png', fullPage: true });

  await login(page, 'builder@example.org');
  await page.goto(base + '/Builder');
  await page.locator('.wf-tile a.btn.primary').first().click();
  await page.waitForSelector('.bld-title');
  await page.click('.bld-tabs button:has-text("Flow")');
  await page.waitForSelector('.pal-item');
  check(await page.locator('.pal-item:has-text("Create ticket")').count() === 0 && await page.locator('.pal-item:has-text("Task")').count() === 1, 'a builder who is not an admin gets the Task step but no help desk steps');
  const builderId = Number(page.url().split('/').pop());
  const refused = await page.evaluate(async (id) => {
    const w = await window.SF.api('GET', '/api/builder/' + id);
    w.definition.flow.nodes.push({ id: 'sneak', type: 'fs_create_ticket', label: 'Ticket', x: 0, y: 0, config: { subject: 'x' } });
    try { await window.SF.api('PUT', '/api/builder/' + id, { name: w.name, description: w.description, category: w.category, color: w.color, definition: w.definition }); return 'saved'; }
    catch (e) { return e.message; }
  }, builderId);
  check(refused.includes('Only an administrator'), 'the server refuses help desk steps from a non-admin (' + refused.slice(0, 60) + ')');

  note('13d-3. field trip with a bus: booked by the Transportation team, no help desk');
  await login(page, 'teacher@example.org');
  await page.goto(base + '/Start/4');
  await page.waitForSelector('.sf-form');
  await field('Where are you going?').locator('input').fill('Museum of Natural History');
  await page.waitForFunction(() => document.querySelectorAll('.sf-field select option').length > 3);
  await field('Department').locator('select').selectOption({ label: 'Science' });
  await field('Date of trip').locator('input').fill(new Date(Date.now() + 60 * 864e5).toISOString().slice(0, 10));
  await field('Number of students').locator('input').fill('30');
  await field('Number of chaperones').locator('input').fill('3');
  await page.locator('.sf-check:has-text("We need a bus") input').check();
  await field('Bus quote').waitFor({ state: 'visible' });
  await field('Bus quote').locator('input').fill('520');
  await field('How does this trip').locator('textarea').fill('Evolution unit');
  await page.click('main button[type=submit]');
  await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}/);
  const busTrip = page.url();
  await login(page, 'principal@example.org');
  await page.goto(busTrip);
  await page.click('button[name=decision][value=approve]');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.page-head .pill').textContent()) === 'Waiting on a task', 'an approved trip with a bus waits on Transportation');
  await login(page, 'admin@example.org');
  await page.goto(busTrip);
  await page.waitForSelector('.task-box .sf-form');
  check((await page.locator('.task-box').textContent()).includes('Students: 30, chaperones: 3'), 'the Transportation task has the trip details');
  check((await field('Final cost').locator('input').inputValue()) === '520', 'the final cost starts from the quote');
  await field('Bus company').locator('input').fill('Coach USA');
  await field('Pick-up time').locator('input').fill('07:45');
  await field('Confirmation number').locator('input').fill('C-118');
  await page.screenshot({ path: S + '/shots/55-bus-task.png', fullPage: true });
  await page.click('.task-box button[type=submit]');
  await page.waitForFunction(() => document.querySelector('.page-head .pill')?.textContent === 'Completed', null, { timeout: 10000 });
  check(!(await page.locator('.timeline').textContent()).includes('Freshservice'), 'no help desk ticket is created for a field trip');
  await login(page, 'teacher@example.org');
  await page.goto(base + '/Notifications');
  check((await page.locator('body').textContent()).includes('Your bus is booked with Coach USA, picking up at 07:45 (confirmation C-118).'), 'the organiser is told the bus details');
};
