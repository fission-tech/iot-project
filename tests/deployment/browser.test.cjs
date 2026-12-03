const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const net = require('node:net');
const { spawn } = require('node:child_process');
const { chromium } = require('playwright');
const root = path.resolve(__dirname, '../..');
test('registry page creates and edits records without losing metric identity', { timeout: 60000 }, async () => {
  const logs = path.join(root, 'logs/dotnet-qbee'); fs.mkdirSync(logs, { recursive: true });
  const directory = fs.mkdtempSync(path.join(logs, 'browser-'));
  const listener = net.createServer(); await new Promise(resolve => listener.listen(0, '127.0.0.1', resolve));
  const port = listener.address().port; await new Promise(resolve => listener.close(resolve));
  const baseURL = `http://127.0.0.1:${port}`, password = 'x';
  const statusPath = path.join(directory, 'status.json');
  const app = spawn('dotnet', [path.join(logs, 'browser-app/EdgeGateway.Configuration.dll'), '--Configuration:Url=' + baseURL,
    '--Configuration:DatabasePath=' + path.join(directory, 'configuration.db'), '--GatewayStatus:Path=' + statusPath,
    '--Gateway:Id=ui-edge-01', '--Management:RequireAuthentication=true', '--Management:Password=' + password],
    { cwd: root, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
  let output = ''; app.stdout.on('data', data => output += data); app.stderr.on('data', data => output += data);
  let browser;
  try {
    for (let attempt = 0; attempt < 100; attempt++) {
      if (app.exitCode !== null) throw new Error(output);
      if (await fetch(baseURL + '/health').then(r => r.ok).catch(() => false)) break;
      await new Promise(resolve => setTimeout(resolve, 100));
    }
    browser = await chromium.launch(process.env.BROWSER_CHANNEL ? { channel: process.env.BROWSER_CHANNEL } : {});
    const context = await browser.newContext({ httpCredentials: { username: 'admin', password }, viewport: { width: 1400, height: 1000 } });
    const page = await context.newPage(), errors = []; page.on('pageerror', error => errors.push(error.message));
    await page.goto(baseURL + '/register'); await page.getByRole('heading', { name: 'Device registry' }).waitFor();
    const auth = 'Basic ' + Buffer.from('admin:' + password).toString('base64');
    const read = route => fetch(baseURL + route, { headers: { Authorization: auth } }).then(r => r.json());
    await page.getByRole('button', { name: 'Add interface', exact: true }).click();
    assert.equal(await page.getByRole('combobox', { name: 'Type', exact: true }).inputValue(), 'ModbusTcp');
    assert.equal(await page.getByRole('combobox', { name: 'Type', exact: true }).locator('option[value="ModbusRtu"]').isDisabled(), true);
    assert.equal(await page.getByLabel('TCP port', { exact: true }).inputValue(), '502');
    await page.getByLabel('Interface ID', { exact: true }).fill('ui-tcp');
    await page.getByLabel('Host', { exact: true }).fill('192.168.10.50');
    await page.screenshot({ path: path.join(logs, 'interface-form-desktop.png') });
    await page.getByRole('button', { name: 'Save', exact: true }).click();
    await page.getByText('192.168.10.50:502', { exact: true }).waitFor();
    await page.getByRole('button', { name: 'Add device', exact: true }).click();
    await page.getByLabel('Device ID', { exact: true }).fill('ui-meter-01');
    await page.getByLabel('Description', { exact: true }).fill('<img src=x onerror=alert(1)>');
    await page.getByLabel('Name', { exact: true }).fill('Temperature');
    await page.getByLabel('Unit', { exact: true }).fill('°C');
    await page.getByRole('button', { name: 'Save', exact: true }).click();
    const row = page.locator('#devices tr').filter({ hasText: 'ui-meter-01' }); await row.waitFor();
    const before = await read('/devices/ui-meter-01'); assert.ok(before.metrics[0].id);
    const interfaceRow = page.locator('#interfaces tr').filter({ hasText: 'ui-tcp' });
    await interfaceRow.getByRole('button', { name: 'Edit', exact: true }).click();
    assert.equal(await page.getByLabel('Interface ID', { exact: true }).getAttribute('readonly'), '');
    assert.equal(await page.getByLabel('Host', { exact: true }).inputValue(), '192.168.10.50');
    await page.getByLabel('Host', { exact: true }).fill('192.168.10.51');
    await page.getByLabel('TCP port', { exact: true }).fill('1502');
    await page.getByRole('button', { name: 'Save', exact: true }).click();
    await page.locator('#editor').waitFor({ state: 'hidden' });
    assert.deepEqual((await read('/interfaces/ui-tcp')).settings, { host: '192.168.10.51', port: 1502 });
    assert.equal((await read('/devices/ui-meter-01')).metrics[0].id, before.metrics[0].id);
    await interfaceRow.getByRole('button', { name: 'Edit', exact: true }).click();
    await page.getByLabel('Host', { exact: true }).fill('not-saved');
    await page.getByRole('button', { name: 'Cancel', exact: true }).click();
    assert.equal((await read('/interfaces/ui-tcp')).settings.host, '192.168.10.51');
    assert.equal(await row.locator('img').count(), 0, 'description must be plain text');
    await row.getByRole('button', { name: 'Edit', exact: true }).click();
    await page.getByLabel('Name', { exact: true }).fill('Room temperature');
    await page.getByRole('button', { name: 'Save', exact: true }).click();
    await page.locator('#editor').waitFor({ state: 'hidden' });
    assert.equal((await read('/devices/ui-meter-01')).metrics[0].id, before.metrics[0].id);
    await row.getByRole('button', { name: 'Disable', exact: true }).click();
    await row.getByRole('button', { name: 'Enable', exact: true }).waitFor();
    assert.equal((await read('/devices/ui-meter-01')).enabled, false);
    await row.getByRole('button', { name: 'Enable', exact: true }).click();
    await row.getByRole('button', { name: 'Disable', exact: true }).waitFor();
    await page.locator('#brokers tr').first().getByRole('button', { name: 'Edit', exact: true }).click();
    await page.getByLabel('Keep alive (seconds)', { exact: true }).fill('45');
    await page.getByRole('button', { name: 'Save', exact: true }).click();
    await page.locator('#editor').waitFor({ state: 'hidden' }); assert.equal((await read('/brokers/local')).keepAliveSeconds, 45);
    const diagnostics = page.locator('#devices .device-diagnostics');
    const deviceStatus = { deviceId: 'ui-meter-01', state: 'polling', endpoint: '192.168.10.51:1502 unit 1',
      frames: ['holding 0+1'], lastSeq: 42, failures: 0, lastPollAt: new Date().toISOString(),
      lastSuccessAt: new Date().toISOString(), lastError: null, lastRaw: [{ register: 'holding', start: 0, values: [257] }] };
    const writeStatus = (device = deviceStatus, gatewayId = 'ui-edge-01', updatedAt = new Date()) =>
      fs.writeFileSync(statusPath, JSON.stringify({ updatedAt, gatewayId, upstream: 'must not expose gateway internals',
        devices: [{ ...device, lastValues: { internal: 'not needed by registry' } }] }));
    writeStatus();
    await row.getByText('polling', { exact: true }).waitFor();
    assert.equal(await row.locator('.badge.polling').count(), 1);
    assert.equal(await page.locator('#device-count').textContent(), '1');
    assert.equal(await page.getByRole('columnheader', { name: 'Unit ID', exact: true }).count(), 1);
    assert.equal(await page.getByRole('columnheader', { name: 'Poll interval', exact: true }).count(), 1);
    assert.match(await diagnostics.textContent(), /last reading #42.*polled \d+ s ago.*last good \d+ s ago/);
    assert.match(await diagnostics.textContent(), /frames: holding 0\+1.*last raw: holding 0\.\.0: 257/);
    assert.equal(await page.getByRole('heading', { name: 'Gateway status' }).count(), 0);
    assert.deepEqual(await read('/device-status'), { gatewayId: 'ui-edge-01', devices: [deviceStatus] });
    await page.screenshot({ path: path.join(logs, 'registry-desktop.png'), fullPage: true });
    const error = 'Connection timed out <img src=x onerror=alert(1)>';
    writeStatus({ ...deviceStatus, state: 'offline', failures: 3, lastError: error });
    await row.getByText('offline', { exact: true }).waitFor();
    assert.equal(await row.locator('.badge.offline').count(), 1);
    assert.match(await diagnostics.textContent(), /3 failed poll\(s\) in a row/);
    assert.equal(await diagnostics.locator('.error').textContent(), error);
    assert.equal(await diagnostics.locator('img').count(), 0, 'errors must be plain text');
    await row.getByRole('button', { name: 'Disable', exact: true }).click();
    await row.getByText('Disabled', { exact: true }).waitFor();
    assert.equal(await diagnostics.textContent(), 'Not polled (disabled).');
    await row.getByRole('button', { name: 'Enable', exact: true }).click();
    await row.getByText('offline', { exact: true }).waitFor();
    await page.screenshot({ path: path.join(logs, 'registry-offline.png'), fullPage: true });
    for (const state of ['connecting', 'failing']) {
      writeStatus({ deviceId: 'ui-meter-01', state });
      await page.getByRole('button', { name: 'Refresh', exact: true }).click();
      await row.getByText(state, { exact: true }).waitFor();
      assert.match(await diagnostics.textContent(), /last good never/);
      assert.match(await diagnostics.textContent(), /frames: —/);
    }
    writeStatus({ ...deviceStatus, lastRaw: [] });
    await page.getByRole('button', { name: 'Refresh', exact: true }).click();
    await row.getByText('polling', { exact: true }).waitFor();
    assert.doesNotMatch(await diagnostics.textContent(), /last raw:/);
    await page.setViewportSize({ width: 390, height: 844 });
    await page.screenshot({ path: path.join(logs, 'registry-mobile.png'), fullPage: true });
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'table must scroll within the page');
    fs.writeFileSync(statusPath, JSON.stringify({ updatedAt: new Date(Date.now() - 20000), gatewayId: 'ui-edge-01' }));
    await page.getByRole('button', { name: 'Refresh', exact: true }).click();
    await row.getByText('Status unavailable', { exact: true }).waitFor();
    assert.doesNotMatch(await diagnostics.textContent(), /last reading|last raw|Connection timed out/);
    writeStatus(deviceStatus, 'wrong-gateway');
    await page.getByRole('button', { name: 'Refresh', exact: true }).click();
    assert.deepEqual(await read('/device-status'), { gatewayId: 'ui-edge-01', devices: [] });
    await row.getByText('Status unavailable', { exact: true }).waitFor();
    fs.unlinkSync(statusPath);
    await page.getByRole('button', { name: 'Refresh', exact: true }).click();
    await row.getByText('Status unavailable', { exact: true }).waitFor();
    page.once('dialog', dialog => dialog.accept());
    await row.getByRole('button', { name: 'Delete', exact: true }).click();
    await page.getByText('No devices registered. Add an interface, then add a device.').waitFor();
    assert.equal(await page.locator('#device-count').textContent(), '0');
    assert.equal(await diagnostics.count(), 0);
    assert.deepEqual(errors, []);
    console.log('PASS: Registry CRUD, polling diagnostics, badges, safe errors, mobile layout and fresh/stale/missing/wrong-gateway status.');
  } finally {
    if (browser) await browser.close();
    if (app.exitCode === null) { const ended = new Promise(resolve => app.once('exit', resolve)); app.kill(); await ended; }
    fs.writeFileSync(path.join(directory, 'service.log'), output);
  }
});

test('environment passwords have no application length or character restriction and keep authentication enabled', { timeout: 60000 }, async () => {
  for (const password of ['', ' ', 'quotes\'"\\:$${SHELL}\r\n\t雪🙂 trailing  ', '\uFEFF', 'x'.repeat(4096)]) {
    const directory = fs.mkdtempSync(path.join(root, 'logs/dotnet-qbee/password-api-'));
    const listener = net.createServer(); await new Promise(resolve => listener.listen(0, '127.0.0.1', resolve));
    const port = listener.address().port; await new Promise(resolve => listener.close(resolve));
    const baseURL = `http://127.0.0.1:${port}`;
    const app = spawn('dotnet', [path.join(root, 'logs/dotnet-qbee/browser-app/EdgeGateway.Configuration.dll'),
      '--Configuration:Url=' + baseURL, '--Configuration:DatabasePath=' + path.join(directory, 'configuration.db'),
      '--Gateway:Id=password-check', '--Management:RequireAuthentication=true'],
      { cwd: root, env: { ...process.env, Management__Password: password }, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
    let output = ''; app.stdout.on('data', data => output += data); app.stderr.on('data', data => output += data);
    try {
      for (let attempt = 0; attempt < 100; attempt++) {
        if (app.exitCode !== null) throw new Error(output);
        if (await fetch(baseURL + '/health').then(r => r.ok).catch(() => false)) break;
        await new Promise(resolve => setTimeout(resolve, 100));
      }
      const headers = value => ({ Authorization: 'Basic ' + Buffer.from(value, 'utf8').toString('base64') });
      assert.equal((await fetch(baseURL + '/devices')).status, 401, 'missing credentials must still be refused');
      assert.equal((await fetch(baseURL + '/devices', { headers: headers('admin:' + password) })).status, 200);
      assert.equal((await fetch(baseURL + '/devices', { headers: headers('admin:' + password + 'wrong') })).status, 401);
      assert.equal((await fetch(baseURL + '/devices', { headers: headers('other:' + password) })).status, 401);
    } finally {
      if (app.exitCode === null) { const ended = new Promise(resolve => app.once('exit', resolve)); app.kill(); await ended; }
    }
  }
  console.log('PASS: Empty, whitespace, special, Unicode and long environment passwords; anonymous/wrong credentials rejected.');
});
