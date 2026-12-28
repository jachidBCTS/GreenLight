// Browser test area: 13. permissions
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page, field } = c;
  note('13. permissions');
  const statusOf = (url, method = 'GET', body) => page.evaluate(async ([u, m, b]) => {
    const r = await fetch(u, { method: m, redirect: 'manual', headers: Object.assign({ RequestVerificationToken: document.querySelector('meta[name=csrf-token]').content }, b ? { 'Content-Type': 'application/json' } : {}), body: b ? JSON.stringify(b) : undefined });
    return r.status;
  }, [url, method, body]);
  await login(page, 'builder@example.org');
  check(await page.locator('.sidebar a[href="/Builder"]').count() === 1, 'a member of the builders group gets the Build menu');
  check(await page.locator('.sidebar a[href="/Admin/Settings"]').count() === 0, 'but not the Admin menu');
  await page.goto(base + '/Chains');
  await page.waitForSelector('#chain-actions button');
  await page.evaluate(async () => {
    await fetch('/api/chains', { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: document.querySelector('meta[name=csrf-token]').content },
      body: JSON.stringify({ name: 'Builder sign-off', shared: false, steps: [{ name: 'Lead', approvers: ['admin@example.org'] }] }) });
  });
  await page.reload();
  await page.waitForSelector('.chain-card:has-text("Builder sign-off") button:has-text("Make shared template")');
  page.once('dialog', (d) => d.accept());
  await page.click('.chain-card:has-text("Builder sign-off") button:has-text("Make shared template")');
  await page.waitForFunction(() => [...document.querySelectorAll('.chain-card')].some((c) => c.textContent.includes('Builder sign-off') && !c.textContent.includes('Make shared template')));
  check(await page.locator('.chain-card:has-text("Builder sign-off")').count() === 1, 'a builder turns their own chain into a shared template (moved, not copied)');
  await page.goto(base + '/Builder');
  check(await page.locator('.wf-tile').count() === 0, 'a builder does not see workflows they do not own');
  check(await statusOf('/api/builder/1') === 404, 'a builder cannot load another workflow in the builder API');
  check(await statusOf('/api/builder/1', 'PUT', { name: 'Hijacked', definition: {} }) === 404, 'or save over it');
  check(await statusOf('/api/builder/1/publish', 'POST', { name: 'Hijacked', definition: {} }) === 404, 'or publish over it');
  check((await page.goto(base + '/Builder/Edit/1')).status() === 404, 'or open it in the builder');
  await page.goto(base + '/Requests');
  check(await page.locator('.seg').count() === 0, 'a builder with no workflows has no wider view of requests');
  check((await page.goto(base + '/Requests/Detail/1')).status() === 404, 'a builder cannot open requests on workflows they do not own');
  check((await page.goto(base + '/Admin/Audit')).url().includes('/Account/Denied'), 'the audit log is admin-only');

  await page.goto(base + '/Builder');
  check(await page.locator('[data-open-dialog="new-dialog"]').count() === 0 && await page.locator('#import-file').count() === 0, 'a builder who is not an admin cannot create or import forms');
  const created = await page.evaluate(async () => {
    const token = document.querySelector('meta[name=csrf-token]').content;
    const body = new URLSearchParams({ name: 'Sneaky form', trigger: 'form', __RequestVerificationToken: token });
    const r = await fetch('/Builder?handler=Create', { method: 'POST', body, redirect: 'follow' });
    return r.url;
  });
  await page.goto(base + '/Builder');
  check(!created.includes('/Builder/Edit/') && (await page.locator('.wf-tile').count()) === 0, 'and the server refuses a create sent anyway');

  // An admin creates the form and makes the builder its owner.
  await login(page, 'admin@example.org');
  await page.goto(base + '/Builder');
  await page.click('[data-open-dialog]');
  await page.fill('#new-name', 'Lab Booking');
  await page.click('dialog button.primary');
  await page.waitForSelector('.bld-palette');
  const labId = Number(page.url().split('/').pop());
  await page.click('.bld-palette .pal-item:has(strong:text-is("Short text"))');
  await page.locator('.bld-inspector .b-row').first().locator('input').fill('Which lab?');
  await page.click('.bld-tabs button:has-text("Flow")');
  await page.locator('.fl-node:has-text("Form submitted")').click();
  await page.click('.bld-palette .pal-item:has(strong:text-is("End"))'); // connects Start to a finishing step
  await page.click('.bld-tabs button:has-text("Settings")');
  check((await page.locator('.bld-settings textarea').nth(1).inputValue()).includes('admin@example.org'), 'the creator is the owner');
  await page.locator('.bld-settings textarea').nth(1).fill('admin@example.org\nbuilder@example.org');
  await page.locator('.b-audience .choice').nth(1).click();
  await page.locator('.b-checks label:has-text("Science Department") input').check();
  await page.locator('.b-checks label:has-text("All Staff") input').uncheck();
  await page.screenshot({ path: S + '/shots/28-builder-access.png', fullPage: true });
  await page.click('.bld-actions button:has-text("Publish")');
  await page.waitForFunction(() => /Published version/.test(document.querySelector('.toast')?.textContent || ''));

  // The owner changes the steps, but not the form.
  await login(page, 'builder@example.org');
  await page.goto(base + '/Builder');
  check(await page.locator('.wf-tile').count() === 1 && await page.locator('.wf-tile button:has-text("Delete")').count() === 0 && await page.locator('.wf-tile button:has-text("Duplicate")').count() === 0,
    'the owner sees the workflow they were given, without Duplicate or Delete');
  check(await page.locator('.wf-tile button:has-text("Switch off")').count() === 0, 'and without Switch off: only admins take a form offline');
  const toggled = await page.evaluate(async (id) => {
    const body = new URLSearchParams({ id: String(id), __RequestVerificationToken: document.querySelector('meta[name=csrf-token]').content });
    await fetch('/Builder?handler=Toggle', { method: 'POST', body });
    return (await fetch('/Start/' + id)).status;
  }, labId);
  check(toggled === 200, 'the server refuses a switch-off sent by an owner (form still opens: ' + toggled + ')');
  await page.click('.wf-tile a:has-text("Edit steps")');
  await page.waitForSelector('.bld-title');
  check(await page.locator('.bld-tabs button:has-text("Form")').count() === 0 && (await page.locator('.bld-tabs button.on').textContent()) === 'Flow', 'the owner gets the Flow tab, and no Form tab');
  await page.locator('.fl-node:has-text("Form submitted")').click();
  await page.click('.bld-palette .pal-item:has(strong:text-is("Send notification"))');
  // Queue #80: builder people boxes suggest staff addresses as you type.
  const sendTo = page.locator('.bld-inspector textarea').first();
  check(await sendTo.getAttribute('data-people') === 'multi', 'the Send to box is a people box');
  await sendTo.fill('');
  await sendTo.pressSequentially('avery', { delay: 30 });
  await page.waitForSelector('.people-pop:not([hidden]) li', { timeout: 5000 });
  check((await page.locator('.people-pop').textContent()).includes('admin@example.org'), 'builder people boxes suggest staff addresses');
  await sendTo.press('Escape');
  await sendTo.fill('{{submitter.email}}');
  await page.locator('.bld-inspector textarea').nth(1).fill('Lab booking received');
  const sendNode = page.locator('.fl-node:has-text("Send notification")');
  check(await sendNode.count() === 1, 'the owner can add a step');
  await page.click('.bld-tabs button:has-text("Settings")');
  check((await page.locator('.bld-settings').first().textContent()).includes('changed by an administrator') && await page.locator('.bld-settings textarea').count() === 0, 'settings are read-only for the owner');
  await page.click('.bld-actions button:has-text("Save draft")');
  await page.waitForFunction(() => /saved/i.test(document.querySelector('.toast')?.textContent || ''));
  check(true, 'the owner can save a change to the steps');
  const formChange = await page.evaluate(async (id) => {
    const w = await window.SF.api('GET', '/api/builder/' + id);
    const tries = {};
    const save = async (body) => { try { await window.SF.api('PUT', '/api/builder/' + id, body); return 'saved'; } catch (e) { return e.message; } };
    const base = { name: w.name, description: w.description, category: w.category, color: w.color, definition: w.definition };
    tries.question = await save(Object.assign({}, base, { definition: Object.assign({}, w.definition, { form: { fields: w.definition.form.fields.concat([{ key: 'extra', label: 'Extra', type: 'text' }]) } }) }));
    tries.name = await save(Object.assign({}, base, { name: 'Renamed' }));
    tries.owners = await save(Object.assign({}, base, { owners: ['builder@example.org'] }));
    tries.audience = await save(Object.assign({}, base, { audienceGroups: [] }));
    return tries;
  }, labId);
  check(Object.values(formChange).every((m) => m.includes('Only an administrator can change the form')), 'the server refuses form, name, owner and audience changes from an owner (' + JSON.stringify(formChange).slice(0, 120) + ')');

  await login(page, 'teacher@example.org');
  check(await page.locator('.wf-card:has-text("Lab Booking")').count() === 1, 'a member of the audience group sees the form');
  await page.click('.wf-card:has-text("Lab Booking")');
  await page.waitForSelector('.sf-form');
  await field('Which lab?').locator('input').fill('Chemistry 2');
  await page.click('main button[type=submit]');
  await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}/);
  const labRun = page.url();
  check(await page.locator('.actions button:has-text("Cancel request")').count() === 0, 'the requester cannot cancel or retry');

  await login(page, 'principal@example.org');
  check(await page.locator('.wf-card:has-text("Lab Booking")').count() === 0, 'someone outside the group does not see the form');
  check((await page.goto(base + '/Start/' + labId)).status() === 404, 'or open it by address');
  await page.goto(base + '/');
  check(await statusOf('/api/forms/evaluate', 'POST', { workflowId: labId, values: {}, init: true }) === 404, 'or use its API');
  check(await statusOf('/api/forms/submit', 'POST', { workflowId: labId, values: { which_lab: 'x' } }) === 404, 'or submit to it');
  check(await statusOf('/api/forms/drafts', 'POST', { workflowId: labId, values: { which_lab: 'x' } }) === 404, 'or save a draft of it');
  await page.goto(base + '/Requests?scope=department');
  check((await page.locator('h1').textContent()).includes('department') && (await page.locator('.table tbody').textContent()).includes('Field Trip Request'),
    'a department\'s final approver sees that department\'s requests');
  check(!(await page.locator('.table tbody').textContent()).includes('Lab Booking'), 'and not requests from elsewhere');
  await page.goto(base + '/Requests?scope=managed');
  check((await page.locator('h1').textContent()).trim() === 'My requests', 'asking for a wider view without the right falls back to your own');

  await login(page, 'builder@example.org');
  await page.goto(base + '/Requests?scope=managed');
  check(await page.locator('.table tbody tr').count() === 1 && (await page.locator('.table tbody').textContent()).includes('Lab Booking'), 'the owner sees requests on their workflow, and only those');
  await page.goto(labRun);
  // Lab Booking goes straight from Start to End, so the request is already finished: nothing to cancel.
  check((await page.locator('.page-head .pill').first().textContent()).includes('Completed') && await page.locator('.actions button:has-text("Cancel request")').count() === 0,
    'the owner opens the finished request (nothing left to cancel)');
  check((await page.locator('.answers').textContent()).includes('Chemistry 2'), 'the owner can read a request on their workflow');

  // An admin approving on someone's behalf
  const submitTrip = async (place, why = 'Ecology unit') => {
    await login(page, 'teacher@example.org');
    await page.goto(base + '/Start/4');
    await page.waitForSelector('.sf-form');
    await field('Where are you going?').locator('input').fill(place);
    await page.waitForFunction(() => document.querySelectorAll('.sf-field select option').length > 3);
    await field('Department').locator('select').selectOption({ label: 'Science' });
    await field('Date of trip').locator('input').fill(new Date(Date.now() + 60 * 864e5).toISOString().slice(0, 10));
    await field('Number of students').locator('input').fill('20');
    await field('Number of chaperones').locator('input').fill('2');
    await field('How does this trip').locator('textarea').fill(why);
    await page.click('main button[type=submit]');
    await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}/);
    return page.url();
  };
  const behalfRun = await submitTrip('Planetarium', 'Space unit');
  await login(page, 'admin@example.org');
  await page.goto(behalfRun);
  await page.fill('.approve-box textarea', 'Principal is away');
  await page.click('button[name=decision][value=approve]');
  await page.waitForSelector('.flash.ok');
  check((await page.locator('.timeline').textContent()).includes('an admin acting on behalf of principal@example.org'), 'an admin can approve on someone\'s behalf, and the request says so');

  await page.goto(base + '/Admin/Audit');
  const audit = await page.locator('.table tbody').textContent();
  check(audit.includes("Approved on someone's behalf") && audit.includes('Principal is away'), 'the override is in the audit log');
  check(audit.includes('Workflow published') && audit.includes('Lab Booking') && audit.includes('Avery Admin'), 'publishing is in the audit log');
  check(audit.includes('Who can submit changed') && audit.includes('Science Department'), 'audience changes are in the audit log');
  await page.screenshot({ path: S + '/shots/29-audit.png', fullPage: true });
  await page.fill('input[name=q]', 'Lab Booking');
  await page.click('.filters button');
  await page.waitForLoadState();
  check(!(await page.locator('.table tbody').textContent()).includes("Approved on someone's behalf"), 'the audit log can be searched');

  await page.goto(base + '/Admin/People');
  check((await page.locator('tr:has-text("builder@example.org")').textContent()).includes('Entra group “Workflow Builders”'), 'People and Roles shows where a role comes from');
  // #124: the people list has a search box and stays on the search after a change
  await page.fill('input[name=q]', 'builder@');
  await page.click('.filters button');
  await page.waitForLoadState();
  check(await page.locator('main .table').first().locator('tbody tr').count() === 1 && (await page.locator('main').textContent()).includes('1 of '), 'People and Roles can be searched');
  await page.screenshot({ path: S + '/shots/97-people-roles.png', fullPage: true });
  check(await page.locator('nav a[href="/Admin/People"].active').count() === 1 && await page.locator('details[data-nav-group="access"][open]').count() === 1,
    'People and Roles sits under People & Access');
  await page.goto(base + '/Admin/Settings');
  check(await page.locator('#groups').count() === 0 && await page.locator('main tr:has-text("builder@example.org")').count() === 0, 'Settings no longer holds people and groups');
  await page.goto(base + '/Admin/People');
  await page.fill('#g-name', 'Bad');
  await page.fill('#g-id', 'not-a-guid');
  await page.click('button:has-text("Register group")');
  await page.waitForSelector('.flash.bad');
  await page.fill('#g-name', 'Front Office');
  await page.fill('#g-id', '11111111-2222-3333-4444-555555555555');
  await page.click('button:has-text("Register group")');
  await page.waitForSelector('.flash.ok');
  check(await page.locator('#groups code:has-text("11111111-2222-3333-4444-555555555555")').count() === 1, 'an admin can register an Entra group');
  page.once('dialog', (d) => d.accept());
  await page.locator('#groups tr:has-text("Science Department") button:has-text("Remove")').click();
  await page.waitForSelector('.flash.bad');
  check((await page.locator('.flash.bad').textContent()).includes('Lab Booking'), 'a group that limits a form cannot be removed from under it');
  await page.screenshot({ path: S + '/shots/30-settings-groups.png', fullPage: true });

  Object.assign(c, { submitTrip });
};
