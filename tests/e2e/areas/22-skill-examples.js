// Browser test area: 17. Dec 4 batch: form designer skill examples import (#75)
// Run through tests/e2e/run.js (see its header); this file is one part of the whole run.
const path = require('path');
const { base, note, check, login } = require('../helpers');

module.exports = async (c) => {
  const { page } = c;
  note('17. Dec 4 batch: form designer skill examples import (#75)');
  await login(page, 'admin@example.org');
  const skillExamples = path.join(__dirname, '..', '..', '..', '.claude', 'skills', 'greenlight-form-designer', 'examples');
  for (const [file, team] of [['purchase-request.json', 'Business Office'], ['field-trip.json', 'Transportation']]) {
    await page.goto(base + '/Builder');
    await page.setInputFiles('#import-file', path.join(skillExamples, file));
    await page.waitForURL(/Builder\/Edit\/\d+/);
    const importedId = Number(page.url().split('/').pop());
    await page.waitForSelector('.bld-title');
    // The only thing these need from the site is the team the skill tells the admin to create.
    const published = await page.evaluate(async (id) => {
      const w = await window.SF.api('GET', '/api/builder/' + id);
      try {
        const r = await window.SF.api('POST', '/api/builder/' + id + '/publish', { name: w.name, description: w.description, category: w.category, color: w.color, definition: w.definition });
        return r.ok ? 'true' : (r.issues || []).filter((i) => i.severity === 'error').map((i) => i.message).join(' | ');
      } catch (e) { return e.message; }
    }, importedId);
    check(published === 'true' || published.split(' | ').every((m) => m.includes('no team called') && m.includes(team)),
      'a form the skill made imports, and only waits for its team (' + file + ': ' + published.slice(0, 160) + ')');
  }
};
