// Browser test area: 9. departments, approval chains, notifications
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page, field, getJson } = c;
  note('9. departments, approval chains, notifications');
  await login(page, 'admin@example.org');
  await page.goto(base + '/Admin/Departments');
  await page.fill('#new-name', 'Music');
  await page.fill('#new-approvers', 'Principal@Example.org, not-an-email');
  await page.click('.dept-form button.primary');
  await page.waitForSelector('.flash.bad');
  check((await page.locator('.flash.bad').textContent()).includes('not-an-email'), 'bad approver email is refused');
  await page.fill('#new-name', 'Music');
  await page.fill('#new-approvers', 'Principal@Example.org');
  await page.click('.dept-form button.primary');
  await page.waitForSelector('.flash.ok');
  check(await page.locator('input[value="Music"]').count() === 1, 'department added');
  await page.screenshot({ path: S + '/shots/17-departments.png', fullPage: true });

  await login(page, 'teacher@example.org');
  check((await page.evaluate(async () => (await fetch('/Admin/Departments', { redirect: 'manual' })).type)) === 'opaqueredirect', 'staff cannot open department admin');
  await page.goto(base + '/Chains');
  await page.waitForSelector('#chain-actions button');
  check(await page.locator('#chain-actions button').count() === 1, 'staff can create their own chain but not shared templates');
  const sharedAttempt = await page.evaluate(async () => {
    const r = await fetch('/api/chains', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: document.querySelector('meta[name=csrf-token]').content },
      body: JSON.stringify({ name: 'Sneaky', shared: true, steps: [{ name: 'x', approvers: ['a@b.org'] }] }) });
    return r.status;
  });
  check(sharedAttempt === 404, 'staff cannot create a shared template through the API (' + sharedAttempt + ')');
  await page.click('#chain-actions button');
  await page.fill('dialog input[type=text] >> nth=0', 'My trip chain');
  await page.fill('dialog .ce-step input >> nth=0', 'Team leader');
  await page.fill('dialog .ce-step input >> nth=1', 'not an email');
  await page.click('dialog button.primary');
  await page.waitForSelector('dialog .sf-error:not([hidden])');
  check((await page.locator('dialog .sf-error').textContent()).includes('not an email address'), 'chain with a bad email is refused');
  await page.fill('dialog .ce-step input >> nth=1', '');
  await page.locator('dialog .ce-step input >> nth=1').pressSequentially('adm');
  await page.waitForSelector('dialog .people-pop:not([hidden]) li');
  check(await page.locator('dialog .people-pop').count() === 1, 'email suggestions show inside the pop-up window, on top of it');
  await page.screenshot({ path: S + '/shots/18a-chain-suggestions.png' });
  await page.keyboard.press('Escape');
  await page.fill('dialog .ce-step input >> nth=1', 'admin@example.org');
  await page.click('dialog button.primary');
  await page.waitForSelector('.chain-card');
  check((await page.locator('.chain-card').textContent()).includes('Team leader'), 'personal chain saved');
  check(await page.locator('.chain-card button:has-text("Make shared template")').count() === 0, 'staff cannot turn their chain into a shared template');
  await page.screenshot({ path: S + '/shots/18-chains.png' });

  await page.goto(base + '/');
  await page.click('.wf-card:has-text("Field Trip")');
  await page.waitForSelector('.sf-form');
  await field('Where are you going?').locator('input').fill('Liberty Science Center');
  await page.waitForFunction(() => document.querySelectorAll('.sf-field select option').length > 3);
  await field('Department').locator('select').selectOption({ label: 'Music' });
  check((await field('Department').locator('.sf-help').first().textContent()).includes('principal@example.org'), 'form shows who gives final approval');
  const future = new Date(Date.now() + 45 * 864e5).toISOString().slice(0, 10);
  await field('Date of trip').locator('input').fill(future);
  await field('Number of students').locator('input').fill('30');
  await field('Number of chaperones').locator('input').fill('2');
  await field('Cost per student').locator('input').fill('10');
  await field('How does this trip').locator('textarea').fill('Energy unit');
  await page.waitForFunction(() => [...document.querySelectorAll('.sf-field.is-calc output')].some((o) => o.textContent === '$300.00'));
  check(true, 'trip total calculated');
  await page.waitForFunction(() => document.querySelectorAll('.sf-chain select option').length > 1);
  await page.locator('.sf-chain select').first().selectOption({ label: 'My trip chain' });
  check(await page.locator('.sf-chain .ce-step input').nth(1).inputValue() === 'admin@example.org', 'saved chain loaded into the form');
  await page.click('.sf-chain button:has-text("Add a step")');
  await page.locator('.sf-chain .ce-step').nth(1).locator('input').nth(0).fill('Me');
  await page.locator('.sf-chain .ce-step').nth(1).locator('input').nth(1).fill('teacher@example.org');
  await page.screenshot({ path: S + '/shots/19-trip-form.png', fullPage: true });
  await page.click('main button[type=submit]');
  await page.waitForSelector('.sf-banner:not([hidden])');
  check((await field('Number of chaperones').locator('.sf-error').textContent()).includes('every 10 students'), 'ratio rule enforced');
  check((await field('Who needs to approve').locator('.sf-error').textContent()).includes('own request'), 'cannot list yourself as an approver');
  await field('Number of chaperones').locator('input').fill('3');
  await page.locator('.sf-chain .ce-step').nth(1).locator('button[aria-label="Remove step"]').click();
  await page.click('main button[type=submit]');
  await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}/);
  const tripUrl = page.url();
  const track = () => page.locator('.train-track > li').evaluateAll((els) => els.map((li) => li.className + ' | ' + li.textContent.replace(/\s+/g, ' ')));
  let steps = await track();
  check(steps.length === 4 && steps[0].includes('is-done') && steps[0].includes('Submitted')
    && steps[1].includes('is-current') && steps[1].includes('Team leader') && steps[1].includes('Waiting on Avery Admin') && steps[1].includes('Here now · today') && steps[1].includes('Stop 2 of 4')
    && steps[2].includes('is-upcoming') && steps[2].includes('Final approval — Music') && steps[3].includes('Completed'),
    'the request shows every stop: submitted, the requester\'s step (here now, whose desk), the department approver, then done (' + steps.join(' || ') + ')');
  check(await page.locator('.train-stop.is-current.age-fresh').count() === 1, 'the stop it is at is coloured by how long it has waited');
  check((await page.locator('.page-head .sub').textContent()).includes('Music'), 'request is filed under its department');
  await page.screenshot({ path: S + '/shots/20-trip-chain.png', fullPage: true });

  await login(page, 'principal@example.org');
  await page.goto(tripUrl);
  check(await page.locator('.approve-box').count() === 0, 'final approver cannot act before their step');
  await login(page, 'admin@example.org');
  check((await page.locator('.sidebar a[href="/Notifications"] .badge').textContent()).trim() !== '', 'approver has an unread notification badge');
  await page.goto(base + '/Notifications');
  await page.screenshot({ path: S + '/shots/21-notifications.png' });
  await page.click('.note.unread:has-text("Approval needed: Field Trip Request")');
  await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}/);
  check(page.url() === tripUrl, 'notification opens the request');
  check((await page.locator('.approve-box h2').textContent()).includes('Step 1 of 2'), 'approval box shows the step position');
  await page.click('button[name=decision][value=approve]');
  await page.waitForSelector('.flash.ok');
  steps = await track();
  check(steps[1].includes('is-done') && steps[1].includes('Approved by Avery Admin') && steps[2].includes('is-current'), 'the track moved on to the department step (' + steps.join(' || ') + ')');
  await login(page, 'principal@example.org');
  await page.goto(tripUrl);
  await page.click('button[name=decision][value=approve]');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.page-head .pill').first().textContent()) === 'Completed', 'trip completed after the final approver');
  check((await page.locator('.timeline').textContent()).includes('Notified teacher@example.org: Your trip to Liberty Science Center is approved'), 'notification step ran');

  await login(page, 'teacher@example.org');
  // New-notification alerts: the page checks for new ones, updates the bell, plays a chime and shows a pop-up.
  const [, where] = await getJson('/api/notifications/new?after=0');
  check(where.latest > 0 && where.unread >= 2 && where.items.length === 0, 'the alert check reports where things stand without announcing old notifications');
  const [, newer] = await getJson('/api/notifications/new?after=' + (where.latest - 1));
  check(newer.items.length === 1 && newer.items[0].link === '/Notifications?open=' + where.latest, 'the alert check lists notifications newer than the last one seen');
  await page.addInitScript(() => {
    window.__pops = [];
    window.Notification = class { constructor(title, options) { window.__pops.push(title + ' | ' + (options && options.tag)); } static get permission() { return 'granted'; } static requestPermission() { return Promise.resolve('granted'); } };
  });
  await page.goto(base + '/');
  await page.evaluate((last) => { localStorage.setItem('sf.alerts.last', String(last)); localStorage.setItem('sf.alerts.popups', '1'); }, where.latest - 1);
  await page.reload();
  await page.waitForFunction(() => /New notification/.test(document.getElementById('toast')?.textContent || ''), null, { timeout: 8000 });
  const pops = await page.evaluate(() => window.__pops);
  check(pops.length === 1 && pops[0].includes('greenlight-' + where.latest), 'a new notification shows a pop-up and a message on the page (' + pops.join(', ') + ')');
  check(await page.evaluate(() => localStorage.getItem('sf.alerts.last')) === String(where.latest), 'it is announced once');
  await page.goto(base + '/Notifications');
  check(await page.locator('[data-alert-sound]').isChecked() && await page.locator('[data-alert-popups]').isChecked(), 'the Notifications page has the sound and pop-up switches for this device');
  await page.locator('[data-alert-sound]').uncheck();
  check(await page.evaluate(() => localStorage.getItem('sf.alerts.sound')) === '0', 'the sound can be switched off');
  await page.locator('[data-alert-sound]').check();
  await page.screenshot({ path: S + '/shots/21b-alert-settings.png', fullPage: true });
  const myNotes = await page.locator('.note strong').allTextContents();
  check(myNotes.some((t) => t.includes('Your trip to Liberty Science Center is approved')) && myNotes.some((t) => t.startsWith('Completed: Field Trip Request')), 'requester notified of approval and completion');
  await page.click('button:has-text("Mark all as read")');
  await page.waitForLoadState();
  check(await page.locator('.note.unread').count() === 0, 'mark all as read works');
  check(await page.locator('details[data-fold="notes:unread"] .note').count() === 0 && await page.locator('details[data-fold="notes:read"] .note').count() > 0
    && !(await page.locator('details[data-fold="notes:read"]').evaluate((d) => d.open)), 'read notifications move to the folded "Read" group');
  await page.click('details[data-fold="notes:read"] > summary');
  check((await page.locator('details[data-fold="notes:read"]').textContent()).includes('removed after 7 days'), 'the Read group says read ones are removed after 7 days');
  await page.screenshot({ path: S + '/shots/21c-notifications-groups.png', fullPage: true });
  await page.click('details[data-fold="notes:read"] > summary');   // leave it folded for the later checks
  check(await page.locator('.sidebar a[href="/Notifications"] .badge').isHidden(), 'badge clears');
  // Queue #87: open a notification id that is not this person's (the lowest id missing from their own list).
  await page.goto(base + '/Notifications');
  const myNoteIds = new Set(await page.$$eval('a.note', (as) => as.map((a) => Number(new URL(a.href).searchParams.get('open')))));
  let otherNoteId = 1;
  while (myNoteIds.has(otherNoteId)) otherNoteId++;
  await page.goto(base + '/Notifications?open=' + otherNoteId);
  check(/\/Notifications$/.test(page.url()), 'opening another person\'s notification id is harmless');

  await login(page, 'admin@example.org');
  await page.goto(base + '/Requests?all=true');
  await Promise.all([page.waitForURL(/department=\d+/), page.locator('select[name=department]').selectOption({ label: 'Music' })]);
  check(await page.locator('.table tbody tr').count() === 1 && (await page.locator('.table tbody tr').textContent()).includes('Field Trip'), 'requests can be filtered by department');
  await page.goto(base + '/Builder');
  await page.click('.wf-tile:has-text("Field Trip") a.btn');
  await page.waitForSelector('.fld-card');
  await page.click('.bld-tabs button:has-text("Flow")');
  await page.locator('.fl-node:has-text("Trip sign-off")').click();
  await page.waitForSelector('.bld-inspector select');
  check((await page.locator('.bld-inspector').textContent()).includes('Then, the department'), 'builder shows approval chain settings');
  await page.screenshot({ path: S + '/shots/22-builder-chain.png' });
  await page.click('.bld-actions button:has-text("Check")');
  await page.waitForFunction(() => /No problems/.test(document.querySelector('.toast')?.textContent || ''));
  check(true, 'field trip workflow passes the checker in the builder');
  const brokenCheck = await page.evaluate(async () => (await fetch('/api/builder/validate', { method: 'POST',
    headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': document.querySelector('meta[name=csrf-token]').content },
    body: JSON.stringify({ form: 'not an object' }) })).status);
  check(brokenCheck === 400, 'checking a broken workflow gives a message, not a server error (' + brokenCheck + ')');
  await page.goto(base + '/Admin/Settings');
  await page.click('button:has-text("Send me a test email")');
  check((await page.locator('.panel .flash').first().textContent()).includes('not switched on'), 'test email reports that email is off');
};
