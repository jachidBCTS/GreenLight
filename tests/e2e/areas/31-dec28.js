// Browser test area: 21. Dec 28 batch: random codes in addresses (#163), submit for someone else (#159), someone leaves (#156),
// time per step (#160), stuck requests (#158), training videos (#162). Staff-only sign-in (#157) is in 25, choosing what
// go live deletes (#161) in 23. Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const { S, base, note, check, login, requestNumber } = require('../helpers');

module.exports = async (c) => {
  const { page } = c;
  note('21. Dec 28 batch: #156, #158, #159, #160, #162, #163');

  // A small form with one approval; the teacher may submit it for others.
  await login(page, 'admin@example.org');
  await page.goto(base + '/Builder');
  await page.click('[data-open-dialog]');
  await page.fill('#new-name', 'Key request');
  await page.click('dialog button.primary');
  await page.waitForSelector('.bld-palette');
  const id = Number(page.url().split('/').pop());
  await page.click('text=Form settings').catch(() => {});
  const published = await page.evaluate(async (id) => {
    const w = await window.SF.api('GET', '/api/builder/' + id);
    const definition = {
      trigger: { type: 'form' },
      form: { submitForOthers: 'teacher@example.org', fields: [
        { key: 'who', label: 'Name', type: 'text', required: true, default: 'submitter.name' },
        { key: 'room', label: 'Room', type: 'text', required: true }] },
      flow: { nodes: [{ id: 'start', type: 'start', label: 'Form submitted', x: 150, y: 40 },
        { id: 'ok', type: 'approval', label: 'Office approval', x: 150, y: 180, config: { approvers: 'builder@example.org' } },
        { id: 'end', type: 'end', label: 'Done', x: 150, y: 320 }],
      edges: [{ from: 'start', port: 'next', to: 'ok' }, { from: 'ok', port: 'approved', to: 'end' }, { from: 'ok', port: 'rejected', to: 'end' }] },
    };
    try {
      const r = await window.SF.api('POST', '/api/builder/' + id + '/publish', { name: w.name, description: '', category: w.category, color: w.color, definition });
      return JSON.stringify(r.ok !== undefined ? r.ok : r);
    } catch (e) { return e.message; }
  }, id);
  check(published === 'true', 'the form is published (' + published + ')');
  await page.goto(base + '/Builder/Edit/' + id);
  await page.waitForSelector('.bld-title');
  check(await page.locator('h4:has-text("Submitting for someone else")').count() === 1, 'the form settings say who may submit for someone else');

  // Someone not on the list has no such box, and cannot get around that.
  await login(page, 'principal@example.org');
  await page.goto(base + '/Start/' + id);
  await page.waitForSelector('.sf-form');
  check(await page.locator('.sf-for').count() === 0 && !(await page.content()).includes('submitForOthers":"'), 'someone not on the list is not offered it, and the list is not sent to the browser');
  const refused = await page.evaluate(async (id) => {
    try { await window.SF.api('POST', '/api/forms/submit', { workflowId: id, values: { who: 'x', room: '1', _for: 'teacher@example.org' } }); return 'sent'; } catch (e) { return e.message; }
  }, id);
  check(refused.includes('cannot submit this form for someone else'), 'and the server refuses it (' + refused + ')');

  // The teacher sends it for the principal.
  await login(page, 'teacher@example.org');
  await page.goto(base + '/Start/' + id);
  await page.waitForSelector('.sf-for input');
  const nameBox = page.locator('.sf-field:has(label:has-text("Name")) input').last();
  await page.waitForFunction(() => Array.from(document.querySelectorAll('.sf-form input')).some((i) => i.value === 'Taylor Teacher'));
  await page.fill('.sf-for input', 'principal@example.org');
  await page.press('.sf-for input', 'Tab');
  await page.waitForFunction(() => Array.from(document.querySelectorAll('.sf-form input')).some((i) => i.value === 'Pat Principal'));
  check(await nameBox.inputValue() === 'Pat Principal', 'the name filled in changes to the person it is for');
  await page.locator('.sf-field:has(label:has-text("Room")) input').fill('212');
  await page.waitForTimeout(400);
  await page.screenshot({ path: S + '/shots/112-submit-for.png', fullPage: true });
  await page.click('button[type=submit]:has-text("Submit")');
  await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}$/);
  const url = page.url();
  const number = await requestNumber(page);
  check((await page.locator('.hero').textContent()).includes('Taylor Teacher for Pat Principal'), 'the address has a random code; the page says who sent it for whom');
  check(await page.locator('button:has-text("Withdraw")').count() === 0, 'the sender can read it, not change it');
  await page.goto(base + '/Requests');
  check((await page.locator('tbody').textContent()).includes('for Pat Principal'), 'the sender finds it under My Requests');
  check((await page.goto(base + '/Requests/Detail/' + number)).status() === 404, 'its number in the address reads as missing once the site is live');

  await login(page, 'principal@example.org');
  await page.goto(base + '/Notifications');
  check((await page.locator('main').textContent()).includes('Submitted for you'), 'the principal is told');
  check((await page.goto(url)).status() === 200 && await page.locator('button:has-text("Withdraw")').count() === 1, 'the principal is the requester');
  await page.fill('#comment, textarea[name=body]', 'Thanks!');
  await page.click('form[action*="Comment"] button');
  await page.waitForURL(/[0-9a-f]{32}#discussion$/);
  check(!/Detail\/\d+[?#]/.test(await page.content()), 'after an action the address keeps the code');

  // The builder approves it: the sender's access ends, and Reports shows how long the step took.
  await login(page, 'builder@example.org');
  await page.goto(url);
  await page.click('button:has-text("Approve")');
  await page.waitForSelector('.flash.ok');
  await login(page, 'teacher@example.org');
  check((await page.goto(url)).status() === 404, 'the sender no longer opens it once it is finished');

  // A request of the teacher's own, then the teacher leaves.
  await page.goto(base + '/Start/' + id);
  await page.waitForSelector('.sf-for input');
  await page.locator('.sf-field:has(label:has-text("Room")) input').fill('101');
  await page.waitForTimeout(400);
  await page.click('button[type=submit]:has-text("Submit")');
  await page.waitForURL(/Requests\/Detail\/[0-9a-f]{32}$/);
  const own = page.url();
  await login(page, 'admin@example.org');
  await page.goto(base + '/Reports');
  await page.click('summary:has-text("Key request")');
  check((await page.locator('details:has(summary:has-text("Key request"))').first().textContent()).includes('Office approval'), 'Reports shows the time per step');
  await page.locator('details[open] details.step-people summary').first().click().catch(() => {});
  await page.screenshot({ path: S + '/shots/113-step-times.png', fullPage: true });

  await page.goto(base + '/Admin/ReplacePerson?from=teacher@example.org');
  check((await page.locator('#own').textContent()).includes('Key request'), "replace a person lists the leaver's own open requests");
  await page.screenshot({ path: S + '/shots/114-leaver.png', fullPage: true });
  for (const box of await page.locator('#own input[name=runs]').all()) await box.uncheck();
  await page.check('#own label:has-text("Key request") input');
  await page.fill('#own-to', 'builder@example.org');
  await page.click('#own button:has-text("Give to this person")');
  await page.waitForSelector('.flash.warn');
  check((await page.locator('.flash.warn').textContent()).includes('is asked to approve this request'), 'an approver of a request cannot become its requester');
  for (const box of await page.locator('#own input[name=runs]').all()) await box.uncheck();
  await page.check('#own label:has-text("Key request") input');
  await page.fill('#own-to', 'principal@example.org');
  await page.click('#own button:has-text("Give to this person")');
  await page.waitForSelector('.flash.ok');
  await page.goto(own);
  check((await page.locator('.hero').textContent()).includes('Pat Principal'), 'the request now belongs to the person it was given to');

  await page.goto(base + '/Admin/SystemCheck');
  check(await page.locator('#away').count() === 1, 'system check lists requests waiting on someone who is away');
  await page.screenshot({ path: S + '/shots/115-system-check-away.png', fullPage: true });

  // Training videos.
  const mp4 = Buffer.concat([Buffer.from([0, 0, 0, 24]), Buffer.from('ftypisom'), Buffer.alloc(64)]);
  await page.goto(base + '/Admin/Training');
  await page.setInputFiles('#file-staff', { name: 'x.mp4', mimeType: 'video/mp4', buffer: Buffer.from('not a video at all') });
  await page.click('#video-staff button:has-text("Upload")');
  await page.waitForSelector('.flash.bad');
  for (const kind of ['staff', 'admin']) {
    await page.setInputFiles('#file-' + kind, { name: 'x.mp4', mimeType: 'video/mp4', buffer: mp4 });
    await page.click('#video-' + kind + ' button:has-text("Upload")');
    await page.waitForSelector('.flash.ok');
  }
  await page.screenshot({ path: S + '/shots/116-training.png', fullPage: true });
  await login(page, 'principal@example.org');
  check(await page.locator('.training-link').count() === 1, 'Home links to the training video');
  await page.screenshot({ path: S + '/shots/117-home-training.png' });
  const part = await page.request.get(base + '/training/staff', { headers: { Range: 'bytes=0-9' } });
  check(part.status() === 206 && (await page.request.get(base + '/training/admin')).status() === 404, 'staff can play the staff video (in parts); the admin video reads as missing');
  await page.click('.training-link button:has-text("Hide")');
  await page.waitForSelector('.flash.ok');
  check(await page.locator('.training-link').count() === 0, 'the Home link can be hidden');
  await page.goto(base + '/Guide');
  check(await page.locator('#video-staff video').count() === 1 && await page.locator('#video-admin').count() === 0, 'Help shows the staff video only');

  // On a phone.
  await login(page, 'admin@example.org');
  await page.setViewportSize({ width: 390, height: 844 });
  for (const [path, shot] of [['/Admin/ReplacePerson?from=principal@example.org', '118-leaver-phone'], ['/Admin/People#staff-only', '119-people-phone'], ['/Reports', '120-reports-phone']]) {
    await page.goto(base + path);
    check(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), path + ' fits a phone');
    await page.screenshot({ path: S + '/shots/' + shot + '.png', fullPage: true });
  }
  await page.setViewportSize({ width: 1360, height: 900 });
};
