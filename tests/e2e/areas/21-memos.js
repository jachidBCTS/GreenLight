// Browser test area: 16. Dec 2 batch: board memos (#58) and checking their wording (#59)
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const fs = require('fs');
const { S, base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page, post } = c;
  note('16. Dec 2 batch: board memos (#58) and checking their wording (#59)');
  await page.goto(base + '/Builder');
  fs.writeFileSync(S + '/memo.schoolflow.json', JSON.stringify({
    schoolflow: 1, name: 'Home Instruction Admin Notification', description: 'Home instruction with a board memo', category: 'Students', color: 'amber',
    definition: {
      trigger: { type: 'form' },
      form: { fields: [
        { key: 'student', label: 'Student', type: 'student', required: true },
        { key: 'school', label: 'School', type: 'select', options: ['BCA', 'Teterboro'], required: true },
        { key: 'start_date', label: 'Began', type: 'date', required: true, width: 'half' },
        { key: 'end_date', label: 'Ends', type: 'date', required: true, width: 'half' },
        { key: 'rate', label: 'Hourly rate', type: 'currency', required: true },
      ] },
      flow: {
        nodes: [
          { id: 'start', type: 'start', label: 'Form submitted', x: 150, y: 40 },
          { id: 'asst', type: 'approval', label: 'Assistant Superintendent', x: 150, y: 170, config: { approvers: 'admin@example.org' } },
          { id: 'memo', type: 'memo', label: 'Board memo', x: 150, y: 320, config: { reviewers: 'principal@example.org' },
            memo: {
              heading: 'Bergen County Technical Schools', to: 'Pat Lee, Assistant Superintendent', from: '{{submitter.name}}, Supervisor of Special Education',
              re: 'Home Instruction Request for {{INITIALS(student)}} – {{school}}', approvedBy: 'asst',
              paragraphs: [
                { text: 'This memo requests approval from the Board of Education for home instruction for a {{school}} student, {{INITIALS(student)}}, which began {{TEXT(start_date, "MMMM d, yyyy")}} and will end on {{TEXT(end_date, "MMMM d, yyyy")}}.' },
                { text: 'Academic instruction is being provided by a BCTS teacher, at a rate of {{TEXT(rate, "C2")}}.' },
                { text: 'This rate is above the usual rate.', when: 'rate > 100' },
                { text: 'I understand that a Board resolution is necessary for payment.' },
                { text: 'The account to be charged is 11.150.100.101 H.I.' },
                { text: 'Thank you,' },
              ],
            } },
          { id: 'end', type: 'end', label: 'Done', x: 150, y: 470 },
        ],
        edges: [{ from: 'start', to: 'asst' }, { from: 'asst', port: 'approved', to: 'memo' }, { from: 'memo', to: 'end' }],
      },
    },
  }));
  await page.setInputFiles('#import-file', S + '/memo.schoolflow.json');
  await page.waitForURL(/Builder\/Edit\/\d+/);
  const memoFormId = Number(page.url().split('/').pop());
  // Queue #101: the form's letterhead (from area 13v) shows above its memo on the request page too.
  await page.waitForSelector('.bld-tabs');
  await page.click('.bld-tabs button:has-text("Settings")');
  await page.locator('section.bld-settings:has(h3:text-is("Letterhead")) select').selectOption({ label: 'District letterhead' });
  await page.waitForSelector('.letterhead-preview img');
  await page.waitForSelector('.bld-title');
  const memoPublished = await page.evaluate(async (id) => {
    const w = await window.SF.api('GET', '/api/builder/' + id);
    try { return (await window.SF.api('POST', '/api/builder/' + id + '/publish', { name: w.name, description: w.description, category: w.category, color: w.color, definition: w.definition })).ok; } catch (e) { return e.message; }
  }, memoFormId);
  check(memoPublished === true, 'a form with a "Make memo" step publishes (' + memoPublished + ')');
  await page.reload();
  await page.waitForSelector('.bld-tabs');
  await page.click('.bld-tabs button:has-text("Flow")');
  await page.click('.fl-node:has-text("Board memo")');
  await page.waitForSelector('h3:has-text("Make memo")');
  check(await page.locator('label:has-text("Approved line")').count() >= 1 && await page.locator('summary:has-text("Paragraph 3")').count() === 1, 'the memo step shows its lines, approved line and paragraphs');
  await page.screenshot({ path: S + '/shots/87-builder-memo.png', fullPage: true });

  await login(page, 'principal@example.org');
  await page.goto(base + '/Start/' + memoFormId);
  await page.waitForSelector('.sf-form');
  const memoRun = await post('/api/forms/submit', { workflowId: memoFormId, values: {
    student: { id: '20451' }, school: 'BCA', start_date: '2026-11-23', end_date: '2026-12-11', rate: 97 } });
  check(memoRun[0] === 200 && memoRun[1].ok, 'a home instruction request is submitted (' + memoRun[0] + ')');
  await login(page, 'admin@example.org');
  await page.goto(base + '/Requests/Detail/' + memoRun[1].runId);
  await Promise.all([page.waitForNavigation(), page.click('section.approve-box button[value=approve]')]);
  await login(page, 'principal@example.org');
  await page.goto(base + '/Requests/Detail/' + memoRun[1].runId);
  await page.waitForSelector('#memo-review textarea');
  const memoTexts = await page.locator('#memo-review textarea').evaluateAll((els) => els.map((e) => e.value));
  check(memoTexts.length === 5 && memoTexts[0].includes('{{INITIALS(student)}}') && memoTexts[0].includes('November 23, 2026') && !memoTexts.some((t) => t.includes('above the usual')),
    'approving makes the memo and asks for its wording to be checked; the rule left out a paragraph (' + memoTexts.length + ')');
  check(await page.locator('.memo-inline .pill.warn').count() === 1, 'the request lists the memo as a draft');
  check(await page.locator('.memo-inline .memo-body p').count() >= 1, 'the memo is shown on the request page');
  await page.screenshot({ path: S + '/shots/88-memo-review.png', fullPage: true });
  await page.locator('#memo-review textarea').nth(1).fill('Academic instruction is being provided by a BCTS teacher, at a rate of $97.00 an hour.');
  await Promise.all([page.waitForNavigation(), page.click('#memo-review button:has-text("Make the memo final")')]);
  await page.waitForSelector('.memo-inline');
  check(await page.locator('.memo-inline .pill.warn').count() === 0 && await page.locator('.memo-inline a:has-text("Download PDF")').count() === 1, 'the memo is final and can be downloaded');
  await page.screenshot({ path: S + '/shots/89b-request-memo-inline.png', fullPage: true });
  const inlineLetterheads = await page.locator('.memo-inline img.letterhead').count();
  const tops = async (sel) => (await page.locator(sel).first().boundingBox()).y;
  check(await tops('.memo-inline') < await tops('#progress') && await tops('#progress') < await tops('#discussion'),
    'Progress comes after the memo and before Discussion (queue #102)');
  await page.goto(base + '/Requests/Memo/' + (await page.locator('.memo-inline a:has-text("Open")').getAttribute('href')).split('/').pop());
  check(inlineLetterheads === 1 && await page.locator('.memo-page img.letterhead').count() === 1, 'the request page shows the same memo letterhead as the memo page (queue #101)');
  const memoPage = await page.locator('.memo-page').textContent();
  check(memoPage.includes('Home Instruction Request for M.O. – BCA') && memoPage.includes('a BCA student, M.O., which began November 23, 2026') && memoPage.includes('$97.00 an hour'),
    'the memo shows the student initials, dates, rate and the checked wording');
  check(memoPage.includes('Administratively Approved:') && memoPage.includes('Approved electronically'), 'the approved line is signed by the approver');
  await page.screenshot({ path: S + '/shots/89-memo.png', fullPage: true });
  await login(page, 'admin@example.org');
  await page.goto(base + '/Requests/Detail/' + memoRun[1].runId);
  const memoHref = await page.locator('.memo-inline a:has-text("Open")').getAttribute('href');
  await page.goto(base + memoHref);
  check((await page.locator('.memo-page').textContent()).includes('M.O.'), 'the approver (asked to act on the request) sees the initials too, as on the request page');
  const memoPdf = await page.request.get(base + memoHref + '?handler=Pdf');
  const pdfBytes = await memoPdf.body();
  check(memoPdf.headers()['content-type'] === 'application/pdf' && pdfBytes.slice(0, 4).toString() === '%PDF', '“Download PDF” gives the memo as a PDF made by the server (' + memoPdf.headers()['content-type'] + ' ' + (pdfBytes.slice(0, 4).toString() === '%PDF' ? '' : ((pdfBytes.toString().match(/The PDF[^<]*|Too many[^<]*/) || [''])[0])) + ')');
  fs.writeFileSync(S + '/shots/89b-memo.pdf', pdfBytes);
};
