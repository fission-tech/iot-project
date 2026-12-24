// Run against a local lab assistant with fresh incident state and a working model.
const assert = require('node:assert/strict');
const { chromium } = require('playwright');
const base = process.env.IOT_ASSISTANT_URL || 'http://127.0.0.1:5420';
const simulator = 'http://127.0.0.1:15320/api/simulation';
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

async function request(url, method = 'GET', body, expected = 200) {
  const response = await fetch(url, {
    method, headers: { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
    signal: AbortSignal.timeout(10000)
  });
  assert.equal(response.status, expected, url);
  const text = await response.text();
  return text ? JSON.parse(text) : null;
}

async function until(read) {
  for (let attempt = 0; attempt < 45; attempt++) {
    const found = await read();
    if (found) return found;
    await delay(2000);
  }
  throw Error('Timed out waiting for the live Pump-01 incident state.');
}

async function check() {
  const initial = (await request(simulator)).find(device => device.id === 'Pump-01').settings;
  const incidents = () => request(base + '/api/pump-incidents');
  const normal = { ...initial, running: true, scenario: 'normal', load: 70 };
  const set = settings => request(simulator + '/Pump-01', 'PUT', settings);
  assert.equal((await incidents()).length, 0, 'Use an isolated assistant with no earlier incidents.');
  const browser = await chromium.launch({ channel: 'chrome', headless: true });
  try {
    const page = await browser.newPage();
    // Other triggers and the scout can add incidents for other devices.
    const card = id => page.locator('article').filter({ hasText: 'Pump-01 · Incident ' + id + ' ' });
    await page.goto(base + '/#incidents');
    await page.getByRole('heading', { name: 'Live device investigations' }).waitFor();
    await set(normal);
    await delay(33000);
    assert.equal((await incidents()).length, 0, 'A normal load change should not open an incident.');
    await set({ ...normal, scenario: 'restriction', severity: 90 });
    const first = await until(async () => (await incidents()).find(incident => incident.modelDraft));
    assert.ok(first.evidence.tools.length>0 && first.evidence.tools.length<=3);
    assert.ok(first.evidence.tools.some(tool=>!tool.error), 'The draft must have verified follow-up evidence.');
    assert.equal(first.evidence.samples.length, 3);
    assert.ok(first.evidence.samples.every(({values: sample}) => sample.Running === 1 &&
      34 + 0.56 * sample.Load - sample.Flow >= 12 &&
      sample.OutletPressure - (1.2 + 0.05 * sample.Load) >= 0.4));
    assert.deepEqual(first.evidence.previousReviews, []);
    await card(first.id).getByText(/^Investigation evidence \(/).waitFor();
    await request(base + '/api/pump-incidents/' + first.id + '/review', 'POST',
      { decision: 'approved', expectedModelDraft: false }, 409);
    await delay(10000);
    assert.equal((await incidents()).length, 1, 'A sustained fault should keep one incident.');
    const note = 'Check outlet pressure against an independent gauge before confirming a restriction.';
    await card(first.id).getByLabel('Review notes').fill(note);
    await card(first.id).getByRole('button', { name: 'Save correction' }).click();
    await until(async () => (await incidents()).find(incident => incident.id === first.id && incident.note === note));
    await request(base + '/api/pump-incidents/' + first.id + '/review', 'POST',
      { decision: 'approved', expectedModelDraft: true }, 409);
    console.log('PASS normal load step, measured anomaly, one generated draft and saved browser correction.');

    await set(normal);
    await until(async () => (await incidents()).find(incident => incident.id === first.id && incident.recoveredUtc));
    await set({ ...normal, scenario: 'restriction', severity: 90 });
    const second = await until(async () => (await incidents()).find(incident => incident.id !== first.id && incident.modelDraft));
    assert.ok(second.evidence.tools.some(tool=>!tool.error));
    assert.deepEqual(second.evidence.previousReviews.map(review => [review.id, review.decision, review.note]),
      [[first.id, 'corrected', note]]);
    await card(second.id).getByRole('button', { name: 'Approve report' }).click();
    await until(async () => (await incidents()).find(incident => incident.id === second.id && incident.decision === 'approved'));
    console.log('PASS recovery, new report with prior correction in its evidence and browser approval.');
  } finally {
    try { await browser.close(); }
    finally { await set(initial); }
  }
}

check().catch(error => { console.error(error); process.exitCode = 1; });
