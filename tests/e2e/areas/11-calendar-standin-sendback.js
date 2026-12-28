// Browser test area: 13b. calendar, stand-in, send back, discussion, withdraw, print, export, reports
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page, ctx, field, submitTrip } = c;
  note('13b. calendar, stand-in, send back, discussion, withdraw, print, export, reports');
  await login(page, 'admin@example.org');
  await page.goto(base + '/Admin/Calendar');
  await page.fill('#c-name', 'Winter break');
  await page.fill('#c-from', '2026-12-24');
  await page.fill('#c-to', '2026-12-31');
  await page.click('button:has-text("Add")');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.flash.ok').textContent()).includes('6 school days'), 'a closure adds only its weekdays (6)');
  check((await page.locator('tr:has-text("Winter break")').textContent()).includes('Dec 31, 2026'), 'the closure is listed as one range');
  await page.screenshot({ path: S + '/shots/31-calendar.png', fullPage: true });

  await login(page, 'principal@example.org');
  await page.goto(base + '/Away');
  await page.fill('#to', 'principal@example.org');
  await page.fill('#to-date', new Date(Date.now() + 7 * 864e5).toISOString().slice(0, 10));
  await page.click('button:has-text("Save")');
  await page.waitForSelector('.flash.bad');
  check(true, 'you cannot be your own stand-in');
  await page.fill('#to', 'builder@example.org');
  await page.fill('#to-date', new Date(Date.now() + 7 * 864e5).toISOString().slice(0, 10));
  await page.click('button:has-text("Save")');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('tr:has-text("builder@example.org")').textContent()).includes('Active now'), 'a stand-in is saved and active');
  await page.screenshot({ path: S + '/shots/32-away.png', fullPage: true });

  const sentBackUrl = await submitTrip('Wetlands centre');
  check((await page.locator('.timeline').textContent()).includes('builder@example.org can decide in their place'), 'the request says a stand-in can decide');

  await login(page, 'builder@example.org');
  await page.goto(base + '/Approvals');
  check((await page.locator('body').textContent()).includes('Wetlands centre') || await page.locator('.approve-box').count() > 0, 'the stand-in sees the approval');
  await page.goto(sentBackUrl);
  check((await page.locator('.approve-box').textContent()).includes('principal@example.org'), 'the stand-in is told who they are deciding for');
  await page.click('button[name=decision][value=return]');
  await page.waitForSelector('.flash.bad');
  check(true, 'sending back needs a comment saying what to change');
  await page.fill('.approve-box textarea', 'Please bring a third chaperone');
  await page.click('button[name=decision][value=return]');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.page-head .pill').textContent()) === 'Changes requested', 'sent back: status is Changes requested');
  check(await page.locator('a:has-text("Edit and resubmit")').count() === 0, 'only the requester can edit and resubmit');
  // Queue #71: a message is private (not the requester) unless Public is chosen.
  check(await page.locator('input[name=visibility][value=private]').isChecked(), 'a new message starts as private');
  await page.fill('#comment-body', 'Internal: check the bus budget first.');
  await page.click('button:has-text("Post message")');
  await page.waitForSelector('.comments li .pill:has-text("Private")');
  await page.fill('#comment-body', 'Happy to approve once that is fixed.');
  await page.check('input[name=visibility][value=public]');
  await page.click('button:has-text("Post message")');
  await page.waitForFunction(() => document.querySelectorAll('.comments li').length === 2);

  await login(page, 'teacher@example.org');
  await page.goto(sentBackUrl);
  check((await page.locator('#discussion').textContent()).includes('Happy to approve once'), 'the requester sees the discussion');
  check(!(await page.locator('#discussion').textContent()).includes('bus budget'), 'the requester does not see private messages');
  check(await page.locator('input[name=visibility][value=private]').count() === 0, 'the requester has no private option');
  await page.screenshot({ path: S + '/shots/33-changes-requested.png', fullPage: true });
  await page.locator('a:has-text("Edit and resubmit")').first().click();
  await page.waitForSelector('.sf-form');
  check((await page.locator('.copy-bar').textContent()).includes('third chaperone'), 'the edit page repeats what was asked for');
  await page.waitForFunction(() => [...document.querySelectorAll('.sf-field input')].some((i) => i.value === 'Wetlands centre'));
  check(true, 'the edit page is filled with the earlier answers');
  await field('Number of chaperones').locator('input').fill('3');
  await field('Number of chaperones').locator('.sf-was:not([hidden])').waitFor();
  check((await field('Number of chaperones').locator('.sf-was').textContent()) === 'Was: 2', 'a changed answer shows what it was while editing');
  await page.screenshot({ path: S + '/shots/34-revise.png', fullPage: true });
  await page.click('main button[type=submit]');
  await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}/);
  check((await page.locator('.page-head .pill').textContent()) === 'Awaiting approval', 'resubmitted: awaiting approval again');
  check((await page.locator('.timeline').textContent()).includes('Resubmitted with changes by Taylor Teacher (adjusted: Number of chaperones, Students per chaperone)'), 'the history records the resubmission and what changed, including what was worked out from it');
  const edited = page.locator('.answers dt:has-text("Number of chaperones") .edit-badge');
  check(await edited.count() === 1 && (await edited.textContent()).includes('was: 2') && (await edited.getAttribute('title')) === 'Previously: 2', 'the changed answer is marked "Edited · was: 2"');
  check(await page.locator('.edit-badge').count() === 2, 'only the changed answers are marked (' + await page.locator('.edit-badge').count() + ')');

  const printPage = await ctx.newPage();
  await printPage.goto(sentBackUrl.replace('/Detail/', '/Print/'));
  const printed = await printPage.locator('.print-page').textContent();
  check(printed.includes('Wetlands centre') && !printed.includes('Sent back for changes') && !printed.includes('History') && printed.includes('Signature'),
    'the print view has the answers and a signature line, without approvals or history (#96)');
  await printPage.emulateMedia({ media: 'print' });
  check(await printPage.locator('.no-print').isHidden(), 'buttons are left off the printed page');
  await printPage.screenshot({ path: S + '/shots/35-print.png', fullPage: true });
  await printPage.close();

  await login(page, 'builder@example.org');
  await page.goto(sentBackUrl);
  await page.click('button[name=decision][value=approve]');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.timeline').textContent()).includes('standing in for principal@example.org'), 'the history says the decision was made by a stand-in');

  const withdrawUrl = await submitTrip('Recycling plant');
  page.once('dialog', (d) => d.accept());
  await page.click('button:has-text("Withdraw")');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.page-head .pill').textContent()) === 'Cancelled', 'the requester can withdraw a waiting request');
  check(await page.locator('button:has-text("Withdraw")').count() === 0, 'a withdrawn request cannot be withdrawn again');
  await login(page, 'principal@example.org');
  await page.goto(base + '/Notifications');
  check((await page.locator('body').textContent()).includes('Withdrawn'), 'the approver is told it was withdrawn');
  await page.selectOption('#digest', String(16 * 60));
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.flash.ok').textContent()).includes('one summary email a day at 4:00 PM') && await page.locator('#digest').inputValue() === '960', 'a person can choose one summary email a day');
  await page.screenshot({ path: S + '/shots/44-daily-summary.png' });
  await page.selectOption('#digest', '');
  await page.waitForSelector('.flash.ok');
  await page.goto(base + '/Away');
  await page.locator('tr:has-text("builder@example.org") button:has-text("Remove")').click();
  await page.waitForSelector('.flash.ok');

  await login(page, 'teacher@example.org');
  const mine = await page.evaluate(async () => { const r = await fetch('/Requests?handler=Export&scope=managed'); return { status: r.status, type: r.headers.get('content-type'), text: await r.text() }; });
  check(mine.status === 200 && mine.text.includes('"Request #"') && mine.text.includes('Planetarium'), 'staff can export their own requests (asking for more falls back to their own)');
  check(await page.locator('.sidebar a[href="/Reports"]').count() === 0, 'staff with nothing to manage do not see Reports');
  await login(page, 'admin@example.org');
  await page.goto(base + '/Requests?scope=managed&workflow=4');
  check(await page.locator('.table tbody tr').count() >= 3 && !(await page.locator('.table tbody').textContent()).includes('Technology Purchase'), 'the request list can be filtered by form');
  const csv = await page.evaluate(async () => { const r = await fetch('/Requests?handler=Export&scope=managed&workflow=4'); return { status: r.status, type: r.headers.get('content-type'), text: await r.text() }; });
  check(csv.status === 200 && /text\/csv/.test(csv.type) && csv.text.includes('"Where are you going?"') && csv.text.includes('"Wetlands centre"'), 'export gives a spreadsheet file with a column per question');
  await page.goto(base + '/Reports');
  check(Number(await page.locator('.stat strong').first().textContent()) >= 5, 'reports count the requests');
  check((await page.locator('body').textContent()).includes('Field Trip'), 'reports break requests down by form');
  await page.screenshot({ path: S + '/shots/36-reports.png', fullPage: true });
  await page.goto(base + '/Admin/Audit');
  const audit2 = await page.locator('.table tbody').textContent();
  check(audit2.includes('Requests exported') && audit2.includes('Closed days added'), 'exports and calendar changes are in the audit log');
  await page.setViewportSize({ width: 390, height: 800 });
  for (const [name, url] of [['37-mobile-detail', sentBackUrl], ['38-mobile-reports', base + '/Reports'], ['39-mobile-away', base + '/Away'], ['40-mobile-calendar', base + '/Admin/Calendar']]) {
    await page.goto(url);
    const o = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
    check(o <= 0, 'no horizontal overflow on phone: ' + name + ' (' + o + ')');
    await page.screenshot({ path: S + '/shots/' + name + '.png', fullPage: true });
  }
  await page.setViewportSize({ width: 1360, height: 900 });
};
