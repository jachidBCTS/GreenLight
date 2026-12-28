// Browser test area: 18. Dec 5 batch: groups (#94), search (#91), cancel after approval (#90), school year (#92), admin stand-in (#89), replace a person (#88), new school year (#93)
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { requestNumber, S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page, submitTrip } = c;
  note('18. Dec 5 batch: groups (#94), search (#91), cancel after approval (#90), school year (#92), admin stand-in (#89), replace a person (#88), new school year (#93)');
  const groupA = await submitTrip('Science museum', 'Whole department trip');
  await page.goto(groupA);
  const idA = await requestNumber(page);
  const groupB = await submitTrip('Science museum', 'Whole department trip');
  await page.goto(groupB);
  const idB = await requestNumber(page);
  await page.click('summary:has-text("Link with other requests")');
  await page.fill('#group-other', 'abc');
  await page.click('form[action*="handler=LinkGroup"] button:has-text("Link")');
  await page.waitForSelector('.flash.bad');
  await page.click('summary:has-text("Link with other requests")');
  await page.fill('#group-other', idA);
  await page.click('form[action*="handler=LinkGroup"] button:has-text("Link")');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('details summary:has-text("Group #")').textContent()).includes('Group #' + idA + ': 2 requests')
    && await page.locator(`.plain-list a[href="${new URL(groupA).pathname}"]`).count() === 1, 'the requester links two requests into a group, and each lists the other');
  await page.setViewportSize({ width: 390, height: 844 });
  await page.screenshot({ path: S + '/shots/90-group-phone.png', fullPage: true });
  await page.setViewportSize({ width: 1360, height: 900 });

  await page.goto(base + '/Requests');
  await page.fill('input[name=q]', '#' + idB);
  await page.press('input[name=q]', 'Enter');
  await page.waitForLoadState();
  check(await page.locator('.table tbody tr').count() === 1 && (await page.locator('.table tbody').textContent()).includes('#' + idB), 'search finds a request by its number');
  await page.fill('input[name=q]', 'museum');
  await page.press('input[name=q]', 'Enter');
  await page.waitForLoadState();
  await page.screenshot({ path: S + '/shots/91-search.png' });
  await page.fill('input[name=q]', 'zzz-nothing-like-this');
  await page.press('input[name=q]', 'Enter');
  await page.waitForLoadState();
  check((await page.locator('.empty').textContent()).includes('No requests match'), 'a search with no results says so');
  check(await page.locator('select[name=period] option:has-text("This school year")').count() === 1, 'the request list can show this school year');

  await login(page, 'principal@example.org');
  await page.goto(base + '/Approvals');
  check(await page.locator(`.approve-box .pill:has-text("Group #${idA}")`).count() >= 2, 'approvers see the grouped requests marked, side by side');
  await page.screenshot({ path: S + '/shots/92-approvals-group.png', fullPage: true });
  await page.goto(groupA);
  await page.click('button[name=decision][value=approve]');
  await page.waitForSelector('.flash.ok');

  await login(page, 'teacher@example.org');
  await page.goto(groupA);
  check(await page.locator('summary:has-text("Cancel after approval")').count() === 1, 'an approved request offers "Cancel after approval" to its requester');
  await page.click('summary:has-text("Cancel after approval")');
  await page.fill('#cancel-reason', 'The museum closed for repairs');
  page.once('dialog', (d) => d.accept());
  await page.click('form[action*="handler=CancelApproved"] button.danger');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.page-head .pill').first().textContent()).includes('Cancelled') && (await page.locator('.timeline').textContent()).includes('The museum closed for repairs'),
    'the requester cancels after approval, with the reason on the history');
  await login(page, 'principal@example.org');
  await page.goto(base + '/Notifications');
  check((await page.locator('body').textContent()).includes('The museum closed for repairs'), 'the approver is told why it was cancelled');

  await login(page, 'admin@example.org');
  await page.goto(base + '/Reports?period=sy');
  check((await page.locator('.page-head .sub').textContent()).includes('school year') && await page.locator('a:has-text("Spreadsheet of these requests")').count() === 1, 'reports cover this school year, with a spreadsheet');
  await page.screenshot({ path: S + '/shots/93-reports-school-year.png', fullPage: true });

  await page.goto(base + '/Away');
  await page.click('summary:has-text("Set a stand-in for someone else")');
  await page.fill('#for-email', 'teacher@example.org');
  await page.fill('#to-other', 'builder@example.org');
  await page.fill('#until-other', new Date(Date.now() + 3 * 864e5).toISOString().slice(0, 10));
  await page.click('form:has(#for-email) button:has-text("Save")');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.flash.ok').textContent()).includes('can approve for'), 'an admin sets a stand-in for someone who is out');
  await page.click('summary:has-text("Set a stand-in for someone else")');
  await page.screenshot({ path: S + '/shots/94-admin-stand-in.png', fullPage: true });
  await page.locator('details tr:has-text("builder@example.org") button:has-text("Remove")').first().click();
  await page.waitForSelector('.flash.ok');
  await page.goto(base + '/Admin/Audit');
  check((await page.locator('.table tbody').textContent()).includes('Stand-in set for someone else'), 'the admin stand-in is in the audit log');

  await page.goto(base + '/Admin/ReplacePerson?from=principal@example.org');
  check((await page.locator('main').textContent()).includes('Where principal@example.org is named') && await page.locator('h3:has-text("Departments")').count() === 1,
    'replace a person shows where someone is named');
  await page.screenshot({ path: S + '/shots/95-replace-person.png', fullPage: true });
  await page.fill('#to', 'principal@example.org');
  page.once('dialog', (d) => d.accept());
  await page.click('button:has-text("Hand over")');
  await page.waitForLoadState();
  check((await page.locator('.flash.bad').textContent()).includes('different person'), 'a person cannot be handed over to themselves');

  await page.goto(base + '/Admin/SystemCheck');
  check(await page.locator('h2:has-text("New school year")').count() === 1 && (await page.locator('main').textContent()).includes('School calendar'), 'system check lists the new school year reminders');
  await page.click('main button:has-text("Run the checks")');
  await page.waitForLoadState();
  check((await page.locator('main').textContent()).includes('People named in the setup'), 'system check looks at the people named in the setup');
  await page.screenshot({ path: S + '/shots/96-system-check-year.png', fullPage: true });

  // #31 Go live
  await page.goto(base + '/Admin/Settings');
  check(await page.locator('#go-live .pill.warn').count() === 1, 'settings says testing mode');
  await page.goto(base + '/Admin/GoLive');
  await page.fill('#gl-confirm', 'nope');
  await page.click('main button.danger');
  check(await page.locator('.flash.bad').count() === 1, 'go live needs the confirmation word');
  // Queue #161: only ticked requests go. Tick everyone's with "All of these".
  check(await page.locator('input[name=what][value=some]').isChecked() && await page.locator('input[name=runs]:checked').count() === 0, 'go live starts with nothing ticked to delete');
  for (const person of await page.locator('.golive-person').all()) {
    if (!await person.evaluate((d) => d.open)) await person.locator('summary').click();
    await person.locator('[data-golive-all]').check();
  }
  check(/^\d+ requests ticked to delete$/.test(await page.locator('[data-golive-count]').textContent()), 'go live says how many requests are ticked');
  await page.fill('#gl-confirm', 'GO LIVE');
  await page.screenshot({ path: S + '/shots/85-go-live.png', fullPage: true });
  await page.click('main button.danger');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.flash.ok').textContent()).includes('Greenlight is live'), 'go live clears the test data and marks the site live');
  check(await page.locator('main button.danger').count() === 0, 'the clear-out cannot be used again');
  await page.goto(base + '/Requests?scope=managed');
  check(await page.locator('.table tbody tr').count() === 0, 'no requests are left after going live');
};
