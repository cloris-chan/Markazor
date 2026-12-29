import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createServer } from 'node:http';
import { readFile, stat } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { dirname, extname, resolve, sep } from 'node:path';

const repository = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const root = resolve(repository, process.env.MARKAZOR_PUBLISHED_ROOT || 'artifacts/template-smoke/publish/web/wwwroot');
const require = createRequire(new URL('../src/Markazor/package.json', import.meta.url));
const { chromium, firefox, webkit } = require('playwright');
const types = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.json': 'application/json', '.wasm': 'application/wasm', '.svg': 'image/svg+xml', '.png': 'image/png', '.woff2': 'font/woff2', '.ttf': 'font/ttf' };

async function openPublishedSite(t, engine = chromium) {
  await stat(resolve(root, '_markazor/app.html'));
  const server = createServer(async (request, response) => {
    try {
      const url = new URL(request.url, 'http://localhost');
      const path = /^\/(studio|auth)(\/|$)/.test(url.pathname) ? '/_markazor/app.html' : decodeURIComponent(url.pathname);
      let file = resolve(root, '.' + path);
      if (file !== root && !file.startsWith(root + sep)) throw new Error('Outside published directory');
      if ((await stat(file)).isDirectory()) file = resolve(file, 'index.html');
      response.setHeader('Content-Type', types[extname(file)] || 'application/octet-stream');
      response.end(await readFile(file));
    } catch { response.writeHead(404).end('Not found'); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  t.after(async () => {
    server.closeAllConnections();
    await new Promise(resolve => server.close(resolve));
  });
  const browser = await engine.launch();
  t.after(() => browser.close());
  return { browser, origin: `http://127.0.0.1:${server.address().port}` };
}

test('draft images stay out of the published site and the browser offline cache', { timeout: 60000 }, async t => {
  const { browser, origin } = await openPublishedSite(t);
  const page = await browser.newPage();
  const draftUrl = '/drafts/assets/draft-only.png';
  assert.equal((await page.request.get(origin + draftUrl)).status(), 404);
  assert.equal((await page.request.get(origin + '/assets/draft-only.png')).status(), 404);
  await page.goto(origin);
  const paths = await page.evaluate(async () => {
    await navigator.serviceWorker.ready;
    if (!navigator.serviceWorker.controller) {
      await new Promise(resolve => navigator.serviceWorker.addEventListener('controllerchange', resolve, { once: true }));
    }
    const paths = [];
    for (const key of await caches.keys()) {
      const cache = await caches.open(key);
      for (const request of await cache.keys()) paths.push(new URL(request.url).pathname);
    }
    return paths;
  });
  assert.ok(paths.includes('/assets/shared.png'));
  assert.ok(!paths.some(path => path.includes('draft-only.png') || path.includes('/drafts/')));
  await page.context().setOffline(true);
  assert.equal(await page.evaluate(async () => (await fetch('/assets/shared.png')).ok), true);
  assert.equal(await page.evaluate(async path => fetch(path).then(response => response.ok, () => false), draftUrl), false);
});

test('published site boots built-in routes and edits through trimmed Blazor interop', { timeout: 60000 }, async t => {
  const { browser, origin } = await openPublishedSite(t);
  const page = await browser.newPage({ viewport: { width: 1440, height: 1000 }, serviceWorkers: 'block', hasTouch: true });
  page.setDefaultTimeout(8000);
  const errors = [];
  const failed = [];
  const requests = [];
  page.on('pageerror', error => errors.push(error.message));
  page.on('console', message => { if (message.type() === 'error') errors.push(message.text()); });
  page.on('response', response => { if (response.status() >= 400) failed.push(`${response.status()} ${response.url()}`); });
  page.on('request', request => requests.push(request.url()));
  await page.goto(origin);
  await page.waitForLoadState('networkidle');
  assert.ok(!requests.some(url => /markazor-markdown-editor[^/]*\.js/.test(url)), 'Public reading must not load Muya');
  assert.equal(await page.locator('body').getAttribute('data-smoke-shell'), 'custom');
  assert.equal(await page.evaluate(() => getComputedStyle(document.body).getPropertyValue('--markazor-smoke-site-css').trim()), 'custom');
  assert.equal(await page.locator('html').getAttribute('data-markazor-smoke-site-js'), 'custom');

  await page.goto(`${origin}/studio/write?markazor-preview=1`);
  await page.waitForSelector('.is-muya-ready', { timeout: 20000 }).catch(error => {
    assert.fail(`Published editor failed to initialize: ${errors.join('\n')}\n${error.message}`);
  });
  assert.equal(await page.locator('body').getAttribute('data-smoke-shell'), 'custom');
  assert.equal(await page.evaluate(() => getComputedStyle(document.body).getPropertyValue('--markazor-smoke-site-css').trim()), 'custom');
  assert.equal(await page.locator('html').getAttribute('data-markazor-smoke-site-js'), 'custom');
  await page.addStyleTag({ content: '.markazor-muya-popover ::-webkit-scrollbar { width: 16px; height: 16px; }' });
  assert.equal(await page.locator('.mu-container').count(), 1);
  assert.equal(await page.locator('.markazor-markdown-editor-fallback').isVisible(), false);
  assert.equal(await page.locator('.markazor-document-state .markazor-status-pill').innerText(), 'Saved');
  assert.equal(await page.locator('.markazor-markdown-toolbar button').count(), 5);
  await page.getByRole('button', { name: 'Insert block', exact: true }).click();
  const insertMenu = page.locator('.markazor-muya-popover:not([inert]) .mu-quick-insert');
  await insertMenu.getByRole('menuitem', { name: 'Heading 2', exact: true }).waitFor();
  const icons = await insertMenu.locator('.icon-container > i.icon').evaluateAll(elements => elements.map(icon => ({
    width: icon.clientWidth,
    glyphWidth: icon.firstElementChild.getBoundingClientRect().width,
    background: getComputedStyle(icon.firstElementChild).backgroundImage
  })));
  assert.equal(icons.length, 13);
  assert.ok(icons.every(icon => icon.width >= 16 && icon.glyphWidth >= 16 && /\/_content\/Markazor\/editor\/.+\.png/.test(icon.background)), JSON.stringify(icons));
  await page.setViewportSize({ width: 1280, height: 720 });
  await page.waitForFunction(() => {
    const bounds = document.querySelector('.mu-quick-insert').getBoundingClientRect();
    const trigger = document.querySelector('[data-insert-block]').getBoundingClientRect();
    return bounds.top >= 0 && bounds.bottom <= window.innerHeight && (bounds.bottom <= trigger.top || bounds.top >= trigger.bottom);
  });
  await page.setViewportSize({ width: 1440, height: 1000 });
  assert.equal(await page.locator('.markazor-document-state .markazor-status-pill').innerText(), 'Saved', 'Opening Insert must not dirty a published article');
  await page.keyboard.press('Escape');
  await page.locator('.mu-paragraph-content').first().click();
  await page.keyboard.press('End');
  await page.keyboard.insertText(' Published 繁體中文.');
  await page.waitForFunction(() => document.querySelector('.markazor-markdown-editor-fallback')?.value.includes('Published 繁體中文.'));
  await page.getByLabel('Insert image', { exact: true }).click();
  const png = await page.evaluate(() => {
    const canvas = document.createElement('canvas');
    canvas.width = canvas.height = 32;
    return canvas.toDataURL('image/png').split(',')[1];
  });
  await page.evaluate(() => {
    window.revokedImageUrls = [];
    const revoke = URL.revokeObjectURL.bind(URL);
    URL.revokeObjectURL = url => { window.revokedImageUrls.push(url); revoke(url); };
  });
  await page.locator('input[type=file]').setInputFiles({ name: 'published.png', mimeType: 'image/png', buffer: Buffer.from(png, 'base64') });
  await page.waitForFunction(() => document.querySelector('.mu-inline-image img')?.naturalWidth === 32);
  const imagePreviewUrl = await page.locator('.mu-inline-image img').getAttribute('src');
  const markdown = await page.locator('.markazor-markdown-editor-fallback').inputValue();
  assert.ok(markdown.includes('Published 繁體中文.'));
  assert.ok(markdown.includes('../drafts/assets/'));
  assert.match(await page.locator('.markazor-draft-note').innerText(), /public repository/);
  assert.ok(!markdown.includes('blob:'));
  await page.getByRole('button', { name: 'Undo', exact: true }).click();
  await page.getByRole('button', { name: 'Redo', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('.mu-inline-image img')?.naturalWidth === 32);

  await page.getByRole('button', { name: 'Find in article', exact: true }).click();
  assert.equal(await page.getByRole('button', { name: 'Previous match', exact: true }).isDisabled(), true);
  await page.getByRole('searchbox', { name: 'Find text', exact: true }).fill('preview');
  assert.equal(await page.getByRole('searchbox', { name: 'Find text', exact: true }).evaluate(element => element === document.activeElement), true);
  await page.getByRole('button', { name: 'Next match', exact: true }).click();
  await page.getByRole('button', { name: 'Previous match', exact: true }).click();
  await page.getByRole('button', { name: 'Close search', exact: true }).click();
  assert.equal(await page.locator('.markazor-editor-search').count(), 0);

  await page.setViewportSize({ width: 390, height: 844 });
  assert.equal(await page.locator('#markazor-content-browser').isVisible(), false);
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth), 390);
  await page.getByRole('button', { name: 'Insert block', exact: true }).scrollIntoViewIfNeeded();
  const scrollBeforeInsert = await page.evaluate(() => window.scrollY);
  await page.getByRole('button', { name: 'Insert block', exact: true }).click();
  await insertMenu.getByRole('menuitem', { name: 'Table', exact: true }).waitFor();
  assert.equal(await page.evaluate(() => window.scrollY), scrollBeforeInsert, 'Opening a command menu must not scroll Studio');
  const bounds = await insertMenu.boundingBox();
  assert.ok(bounds.x >= 0 && bounds.x + bounds.width <= 390, JSON.stringify(bounds));
  await page.keyboard.press('Escape');
  const tappedText = await page.locator('.mu-paragraph-content').last().innerText();
  await page.locator('.mu-paragraph-content').last().tap();
  await page.locator('.markazor-muya-popover:not([inert]) .mu-front-button').tap();
  await page.locator('.markazor-muya-popover:not([inert]) .mu-front-menu').getByRole('menuitem', { name: 'Duplicate', exact: true }).tap();
  await page.waitForFunction(text => document.querySelector('.markazor-markdown-editor-fallback').value.split(text).length === 3, tappedText);
  await page.getByRole('button', { name: 'Articles', exact: true }).click();
  const openArticle = () => page.getByRole('button', { name: /Hello Workbench/ }).click();
  await Promise.all([page.waitForEvent('dialog').then(dialog => dialog.dismiss()), openArticle()]);
  assert.equal(await page.locator('.markazor-document-title h2').innerText(), 'Workbench Redesign');
  await Promise.all([page.waitForEvent('dialog').then(dialog => dialog.accept()), openArticle()]);
  await page.waitForFunction(() => document.querySelector('.markazor-document-title h2')?.textContent === 'Hello Workbench');
  assert.equal(await page.locator('#markazor-content-browser').isVisible(), false);
  assert.ok(!(await page.locator('.markazor-markdown-editor-fallback').inputValue()).includes('Published 繁體中文.'));
  assert.ok(await page.evaluate(url => window.revokedImageUrls.includes(url), imagePreviewUrl), 'Switching documents must revoke the uploaded image preview');
  await page.route(url => ['/posts/first-update', '/missing'].includes(url.pathname), route =>
    route.fulfill({ path: resolve(root, '_markazor/app.html'), contentType: 'text/html' }));
  await page.goto(`${origin}/posts/first-update`);
  await page.getByRole('heading', { name: 'First Update', exact: true }).waitFor();
  await page.getByText('Short updates and longer articles share the same public content history.', { exact: true }).waitFor();
  await page.goto(`${origin}/missing`);
  await page.getByRole('heading', { name: 'Page not found', exact: true }).waitFor();
  assert.deepEqual(errors, []);
  assert.deepEqual(failed, []);
});

for (const engine of [chromium, firefox, webkit]) {
  test(`${engine.name()}: published Studio previews an uploaded image and restores it with the unsaved draft`,
    { timeout: 60000 }, t => verifyDraftImageRecovery(t, engine));
}

async function verifyDraftImageRecovery(t, engine) {
  const { browser, origin } = await openPublishedSite(t, engine);
  const context = await browser.newContext({ viewport: { width: 1440, height: 1000 }, serviceWorkers: 'block' });
  context.setDefaultTimeout(10000);
  const errors = [];
  const mutations = [];
  context.on('request', request => {
    if (request.method() !== 'GET') mutations.push(request.url());
  });
  async function openWriter() {
    const page = await context.newPage();
    page.on('pageerror', error => errors.push(error.message));
    page.on('console', message => { if (message.type() === 'error') errors.push(message.text()); });
    await page.goto(origin + '/studio/write?markazor-preview=1');
    await page.locator('.is-muya-ready').waitFor({ timeout: 20000 });
    return page;
  }
  const first = await openWriter();
  await first.locator('#markazor-content-browser summary').first().click();
  await first.getByRole('button', { name: 'New Draft', exact: true }).click();
  await first.locator('.markazor-document-details summary').click();
  await first.locator('.markazor-title-field input').fill('Recovered 中文');
  await first.locator('.markazor-path-field input').fill('drafts/chosen.md');
  await first.locator('.markazor-category-field input').fill('日記');
  await first.locator('.markazor-tags-field input').fill('notes, draft');
  await first.locator('.markazor-summary-field textarea').fill('Local summary');
  await first.locator('.markazor-document-details summary').click();
  await first.locator('.mu-paragraph-content').first().click();
  await first.keyboard.press('End');
  await first.keyboard.insertText(' 持續寫作！');
  await first.waitForFunction(() => document.querySelector('.markazor-markdown-editor-fallback').value.includes('持續寫作！'));
  const png = await first.evaluate(() => {
    const canvas = document.createElement('canvas');
    canvas.width = canvas.height = 27;
    return canvas.toDataURL('image/png').split(',')[1];
  });
  await first.getByLabel('Insert image', { exact: true }).click();
  await first.locator('input[type=file]').setInputFiles({ name: 'untitled.png', mimeType: 'image/png', buffer: Buffer.from(png, 'base64') });
  await first.waitForFunction(() => document.querySelector('.mu-inline-image img')?.naturalWidth === 27 &&
    document.querySelector('.markazor-markdown-editor-fallback').value.includes('../drafts/assets/'));
  await first.locator('.mu-inline-image img').waitFor({ state: 'visible' });
  await first.locator('.markazor-local-save').waitFor();
  const body = await first.locator('.markazor-markdown-editor-fallback').inputValue();
  assert.ok(!body.includes('blob:'));
  await first.close();

  const second = await openWriter();
  const copy = second.locator('.markazor-recovery-row');
  await copy.getByText('Recovered 中文').waitFor();
  assert.match(await copy.innerText(), /drafts\/chosen.md/);
  await copy.getByRole('button', { name: 'Restore', exact: true }).click();
  await second.waitForFunction(() => document.querySelector('.mu-inline-image img')?.naturalWidth === 27);
  assert.equal(await second.locator('.markazor-markdown-editor-fallback').inputValue(), body);
  assert.equal(await second.locator('.markazor-path-field input').inputValue(), 'drafts/chosen.md');
  assert.equal(await second.locator('.markazor-title-field input').inputValue(), 'Recovered 中文');
  assert.equal(await second.locator('.markazor-category-field input').inputValue(), '日記');
  assert.equal(await second.locator('.markazor-tags-field input').inputValue(), 'notes, draft');
  assert.equal(await second.locator('.markazor-summary-field textarea').inputValue(), 'Local summary');
  assert.equal(await second.locator('.markazor-recovery-row').count(), 0);
  await second.close();

  const third = await openWriter();
  third.once('dialog', dialog => dialog.accept());
  await third.getByRole('button', { name: 'Discard copy' }).click();
  await third.locator('.markazor-recovery-row').waitFor({ state: 'detached' });
  await third.reload();
  await third.locator('.is-muya-ready').waitFor();
  assert.equal(await third.locator('.markazor-recovery-row').count(), 0);
  assert.deepEqual(mutations, []);
  assert.deepEqual(errors, []);
}

// Keep the real trimmed client and Git data protocol in the test. The repository
// and Actions responses are local fixtures, so no external writes are possible.
async function fixtureRepository(context, origin) {
  const draft = 'drafts/hello.md';
  const blobs = new Map();
  let heldBranch;
  const addBlob = content => {
    const id = String(blobs.size + 1).padStart(40, '0');
    blobs.set(id, Buffer.from(content));
    return id;
  };
  const git = {
    head: 'a'.repeat(40),
    files: new Map([[draft, addBlob('---\ntitle: Hello\nslug: hello\ndraft: true\n---\nOriginal paragraph')]]),
    commits: 0,
    conclusion: null,
    live: false,
    requests: [],
    unexpected: [],
    read(path) { return blobs.get(this.files.get(path)); },
    put(path, content) { this.files.set(path, addBlob(content)); },
    // A branch read can lag behind a successful write. Commits addressed by SHA stay immutable.
    holdBranch() { heldBranch = { head: this.head, files: new Map(this.files) }; },
  };
  let staged;
  let candidate;
  const ref = (sha = git.head) => ({ ref: 'refs/heads/main', object: { sha, type: 'commit' } });
  const tree = (sha, files) => ({
    sha, truncated: false, tree: [...files].map(([path, sha]) => ({ path, sha, mode: '100644', type: 'blob' })),
  });
  const blob = sha => ({ sha, encoding: 'base64', content: blobs.get(sha).toString('base64') });
  await context.route(origin + '/api/setup/status', route => route.fulfill({ json: {
    ready: true, settingsFileExists: true, missingSettings: [],
    site: { name: 'Local site', baseUrls: [origin + '/'] },
    gitHub: { clientId: 'local-test' },
    repository: { owner: 'author', name: 'site', defaultBranch: 'main' },
    theme: { name: 'default' },
    expectedStaticWebAppsBuildSettings: { appLocation: 'src/Site.Web', apiLocation: 'src/Site.Functions', outputLocation: 'wwwroot' },
  } }));
  await context.route(origin + '/api/auth/github/refresh', route => route.fulfill({ json: {
    accessToken: 'local-fixture-token', accessTokenExpiresAtUtc: '2099-12-01T01:00:00Z',
  } }));
  await context.route(origin + '/_markazor/revision.txt*', route => git.live ? route.continue() : route.fulfill({ body: 'unknown' }));
  await context.route('https://api.github.com/**', async route => {
    const request = route.request();
    const url = new URL(request.url());
    const method = request.method();
    const path = decodeURIComponent(url.pathname);
    git.requests.push(method + ' ' + path);
    const respond = (json, status = 200) => route.fulfill({ status, json });
    const input = request.postData() ? request.postDataJSON() : null;
    if (method === 'GET' && path === '/user') return respond({ id: 111 });
    if (method === 'GET' && path === '/repos/author/site') {
      return respond({ name: 'site', full_name: 'author/site', default_branch: 'main', permissions: { pull: true, push: true } });
    }
    const endpoint = path.replace(/^\/repos\/author\/site\//, '');
    if (method === 'GET') {
      if (endpoint === 'git/ref/heads/main') return respond(ref(heldBranch?.head));
      for (const { head, files } of heldBranch ? [heldBranch, git] : [git]) {
        if (endpoint === 'git/commits/' + head) return respond({ sha: head, tree: { sha: 'tree-' + head } });
        if (endpoint === 'git/trees/tree-' + head) return respond(tree('tree-' + head, files));
      }
      if (endpoint.startsWith('git/blobs/')) return respond(blob(endpoint.split('/').pop()));
      if (endpoint.startsWith('contents/')) {
        const file = endpoint.slice('contents/'.length);
        return git.files.has(file) ? respond({ ...blob(git.files.get(file)), path: file }) : respond({ message: 'Not found' }, 404);
      }
      if (endpoint === 'actions/runs' && url.searchParams.get('head_sha') === git.head &&
        url.searchParams.get('branch') === 'main' && url.searchParams.get('event') === 'push') {
        return respond({ workflow_runs: [{
          id: 71, repository: { full_name: 'author/site' }, head_sha: git.head, head_branch: 'main', event: 'push',
          path: '.github/workflows/azure-static-web-apps-test.yml',
          status: git.conclusion ? 'completed' : 'in_progress', conclusion: git.conclusion,
        }] });
      }
    }
    if ((method === 'PUT' || method === 'DELETE') && endpoint.startsWith('contents/')) {
      const file = endpoint.slice('contents/'.length);
      if (input.sha !== git.files.get(file) || input.branch !== 'main') {
        return respond({ message: 'sha mismatch' }, 409);
      }
      if (method === 'DELETE') git.files.delete(file);
      else git.put(file, Buffer.from(input.content, 'base64'));
      git.commits++;
      git.head = String(git.commits + 1).repeat(40);
      return respond({
        content: method === 'DELETE' ? null : { path: file, sha: git.files.get(file) },
        commit: { sha: git.head },
      });
    }
    if (method === 'POST' && endpoint === 'git/blobs') return respond({ sha: addBlob(Buffer.from(input.content, 'base64')) }, 201);
    if (method === 'POST' && endpoint === 'git/trees' && input.base_tree === 'tree-' + git.head) {
      staged = new Map(git.files);
      for (const entry of input.tree) {
        if (entry.sha === null) staged.delete(entry.path);
        else staged.set(entry.path, entry.sha || addBlob(entry.content));
      }
      return respond({ sha: 'candidate', tree: [{ path: 'posts', type: 'tree', sha: 'posts-tree' }] }, 201);
    }
    if (method === 'GET' && endpoint === 'git/trees/candidate' && url.searchParams.get('recursive') === '1') {
      return respond(tree('candidate', staged));
    }
    if (method === 'POST' && endpoint === 'git/commits' && input.parents[0] === git.head && input.tree === 'candidate') {
      candidate = (git.commits === 0 ? 'b' : 'c').repeat(40);
      return respond({ sha: candidate }, 201);
    }
    if (method === 'PATCH' && endpoint === 'git/refs/heads/main' && input.sha === candidate && !input.force) {
      git.head = candidate;
      git.files = staged;
      git.commits++;
      return respond(ref());
    }
    git.unexpected.push(method + ' ' + endpoint);
    return respond({ message: 'Unexpected fixture request' }, 400);
  });
  return git;
}

const button = (page, name) => page.getByRole('button', { name, exact: true });

async function openStudio(t, { expectConflict = false } = {}) {
  const { browser, origin } = await openPublishedSite(t);
  const context = await browser.newContext({ viewport: { width: 1440, height: 1000 }, serviceWorkers: 'block' });
  context.setDefaultTimeout(10000);
  const git = await fixtureRepository(context, origin);
  const errors = [];
  async function open(path) {
    const page = await context.newPage();
    page.on('pageerror', error => errors.push(error.message));
    page.on('console', message => {
      if (message.type() !== 'error') return;
      if (expectConflict && message.text().includes('409 (Conflict)')) return;
      errors.push(message.text());
    });
    await page.goto(origin + path);
    if (path === '/studio/write') {
      await page.locator('.is-muya-ready').or(page.getByText('No documents yet.')).waitFor({ timeout: 20000 });
    }
    return page;
  }
  t.after(() => {
    assert.deepEqual(git.unexpected, []);
    assert.deepEqual(errors, []);
  });
  return { context, open, git, errors };
}

async function append(page, text) {
  await page.locator('.mu-paragraph-content').first().click();
  await page.keyboard.press('End');
  await page.keyboard.insertText(text);
  await page.waitForFunction(text => document.querySelector('.markazor-markdown-editor-fallback')?.value.includes(text), text);
}

test('Content follows the first save and publish even when the branch still returns the previous commit', { timeout: 60000 }, async t => {
  const { git, open } = await openStudio(t);
  git.files.clear();
  const page = await open('/studio/write');
  const content = page.locator('#markazor-content-browser');
  const rows = content.locator('.markazor-article-row');
  const counts = content.locator('.markazor-sidebar-metrics strong');
  const title = '從草稿到上線';
  await content.locator('summary').click();
  await content.getByLabel('Title').fill(title);
  await content.getByLabel('Slug').fill('first-post');
  await button(content, 'New Draft').click();
  await append(page, ' A first post.');

  git.holdBranch();
  await button(page, 'Save').click();
  await page.getByText('Saved to GitHub as a draft.', { exact: true }).waitFor();
  assert.deepEqual([...git.files.keys()], ['drafts/first-post.md']);
  assert.deepEqual(await counts.allTextContents(), ['1', '1', '0']);
  assert.deepEqual(await rows.locator('small').allTextContents(), ['drafts/first-post.md']);
  assert.equal(await rows.locator('.markazor-article-title').innerText(), title);
  assert.equal(await rows.locator('.markazor-draft-badge').count(), 1);

  const search = content.getByRole('searchbox');
  await search.fill('上線');
  git.holdBranch();
  await button(page, 'Publish').click();
  await page.getByText('Published to GitHub.', { exact: true }).waitFor();
  assert.deepEqual([...git.files.keys()], ['posts/first-post.md']);
  assert.deepEqual(await counts.allTextContents(), ['1', '0', '1']);
  assert.equal(await search.inputValue(), '上線');
  assert.deepEqual(await rows.locator('small').allTextContents(), ['posts/first-post.md']);
  assert.equal(await rows.locator('.markazor-article-title').innerText(), title);
  assert.equal(await rows.locator('.markazor-draft-badge').count(), 0);
  assert.equal(await rows.getByRole('checkbox').count(), 0);
  assert.equal(git.commits, 2);
});

test('publishing selected drafts updates the active Content filter in one commit', { timeout: 60000 }, async t => {
  const { git, open } = await openStudio(t);
  git.put('drafts/second.md', '---\ntitle: Second\nslug: second\ndraft: true\n---\nAnother paragraph');
  const page = await open('/studio/write');
  const content = page.locator('#markazor-content-browser');
  await button(content, '2 drafts').click();
  await content.getByRole('checkbox', { name: 'Select Hello' }).check();
  await content.getByRole('checkbox', { name: 'Select Second' }).check();
  git.holdBranch();
  await button(content, 'Publish selected (2)').click();
  await page.getByText('Published 2 drafts to GitHub.', { exact: true }).waitFor();

  assert.equal(git.commits, 1);
  assert.deepEqual(await content.locator('.markazor-sidebar-metrics strong').allTextContents(), ['2', '0', '2']);
  assert.equal(await content.locator('.markazor-article-row').count(), 0);
  assert.equal(await content.locator('.markazor-publish-selected').count(), 0);
  await button(content, '2 public').click();
  assert.deepEqual((await content.locator('.markazor-article-row small').allTextContents()).sort(),
    ['posts/hello.md', 'posts/second.md']);
});

test('two settings forms preserve local input and compare remote changes without a second write', { timeout: 60000 }, async t => {
  const { git, open } = await openStudio(t);
  const path = 'public/markazor.settings.json';
  git.put(path, JSON.stringify({
    site: { name: 'Repository title', description: 'From GitHub', baseUrls: ['https://example.test/'] },
    github: { clientId: 'local-test' },
    repository: { owner: 'author', name: 'site', defaultBranch: 'main' },
    theme: { name: 'default' },
  }));
  const title = page => page.locator('.markazor-site-title-field input');
  const description = page => page.getByLabel('Site Description', { exact: true });
  async function settings() {
    const page = await open('/studio/settings');
    await page.waitForFunction(() => document.querySelector('.markazor-site-title-field input')?.value === 'Repository title',
      null, { timeout: 20000 });
    assert.equal(await description(page).inputValue(), 'From GitHub');
    return page;
  }
  const first = await settings();
  const second = await settings();
  await description(first).fill('Author one saved');
  await button(first, 'Save Settings').click();
  await first.locator('.markazor-deployment a').first().waitFor();
  assert.equal(git.commits, 1);
  await title(second).fill('Author two kept');
  await button(second, 'Save Settings').click();
  await second.locator('.markazor-conflict').waitFor();
  assert.equal(git.commits, 1);
  assert.equal(await title(second).inputValue(), 'Author two kept');
  assert.match(await second.locator('.markazor-conflict textarea').inputValue(), /Author one saved/);
  await button(second, 'Use GitHub settings').click();
  await second.locator('.markazor-conflict').waitFor({ state: 'detached' });
  assert.equal(await description(second).inputValue(), 'Author one saved');
  assert.equal(await title(second).inputValue(), 'Repository title');
  assert.equal(git.requests.filter(request => request.startsWith('PUT ')).length, 1);
});

test('deletion can be cancelled and requires a new confirmation after a conflict', { timeout: 60000 }, async t => {
  const { git, open } = await openStudio(t, { expectConflict: true });
  const page = await open('/studio/write');
  const deletions = () => git.requests.filter(request => request.startsWith('DELETE ')).length;
  async function confirmDelete(accept) {
    const dialog = page.waitForEvent('dialog');
    const click = button(page, 'Delete').click();
    const prompt = await dialog;
    const message = prompt.message();
    if (accept) await prompt.accept();
    else await prompt.dismiss();
    await click;
    return message;
  }
  await append(page, ' Mine!');
  const prompt = await confirmDelete(false);
  assert.match(prompt, /drafts\/hello\.md/);
  assert.match(prompt, /unsaved/i);
  assert.equal(deletions(), 0);
  git.put('drafts/hello.md', '---\ntitle: Hello\nslug: hello\ndraft: true\n---\nOther draft');
  await confirmDelete(true);
  await page.locator('.markazor-conflict').waitFor();
  assert.equal(git.commits, 0);
  assert.equal(await button(page, 'Delete').isDisabled(), true);
  assert.match(await page.locator('.markazor-conflict textarea').first().inputValue(), /Mine!/);
  assert.match(await page.locator('.markazor-conflict textarea').last().inputValue(), /Other draft/);
  page.once('dialog', dialog => dialog.accept());
  await button(page, 'Use GitHub version').click();
  await page.getByText('Using the GitHub version.', { exact: true }).waitFor();
  git.holdBranch();
  assert.match(await confirmDelete(true), /drafts\/hello\.md/);
  await page.getByText('Deleted from GitHub.', { exact: true }).waitFor();
  assert.equal(git.files.has('drafts/hello.md'), false);
  assert.equal(await page.locator('.markazor-article-row').count(), 0);
  assert.equal(git.commits, 1);
  assert.equal(deletions(), 2);
});

test('two Studio tabs keep the selected revision, stage and promote an image, then verify the deployed commit', { timeout: 90000 }, async t => {
  const { context, open, git, errors } = await openStudio(t);
  const review = await open('/studio/write');
  try {
    await review.getByRole('checkbox', { name: 'Select Hello' }).check();
    const edit = await open('/studio/write');
    await append(edit, ' Current draft.');
    const png = await edit.evaluate(() => {
      const canvas = document.createElement('canvas');
      canvas.width = canvas.height = 23;
      return canvas.toDataURL('image/png').split(',')[1];
    });
    await edit.getByLabel('Insert image', { exact: true }).click();
    await edit.locator('input[type=file]').setInputFiles({ name: 'new.png', mimeType: 'image/png', buffer: Buffer.from(png, 'base64') });
    await edit.waitForFunction(() => document.querySelector('.mu-inline-image img')?.naturalWidth === 23);
    await edit.locator('.markazor-local-save').waitFor();
    await button(edit, 'Save').click();
    await edit.getByText('Saved to GitHub as a draft.', { exact: true }).waitFor();
    assert.equal(git.commits, 1);
    assert.equal(await edit.locator('.markazor-deployment a').getAttribute('href'), 'https://github.com/author/site/commit/' + git.head);
    assert.equal(await button(edit, 'Check deployment').count(), 0);
    const image = [...git.files.keys()].find(path => path.startsWith('drafts/assets/'));
    assert.ok(image && git.read('drafts/hello.md').toString().includes('../' + image));
    assert.equal(git.read(image).toString('base64'), png);
    assert.equal(git.files.size, 2);
    await edit.close();

    await review.bringToFront();
    await review.locator('.markazor-publish-selected').click();
    await review.getByText(/Review the files and select the drafts again/).waitFor();
    assert.equal(git.commits, 1);
    assert.equal(await review.locator('.markazor-publish-selected').count(), 0);
    await append(review, ' Earlier draft.');
    await button(review, 'Publish').click();
    const comparison = review.locator('.markazor-conflict textarea');
    await comparison.first().waitFor();
    assert.match(await comparison.first().inputValue(), /Earlier draft/);
    assert.match(await comparison.last().inputValue(), /Current draft/);
    assert.equal(git.commits, 1);
    review.once('dialog', dialog => dialog.accept());
    await button(review, 'Use GitHub version').click();
    await review.waitForFunction(() => document.querySelector('.mu-inline-image img')?.naturalWidth === 23);
    git.holdBranch();
    await button(review, 'Publish').click();
    const state = review.locator('.markazor-deployment [role=status]');
    await review.getByText('Deployment pending', { exact: true }).waitFor();
    assert.equal(git.commits, 2);
    assert.equal(git.head, 'c'.repeat(40));
    assert.equal(git.files.has('drafts/hello.md'), false);
    assert.deepEqual(await review.locator('.markazor-article-row small').allTextContents(), ['posts/hello.md']);
    assert.ok(git.files.has(image), 'Other drafts can still use the shared blob');
    const publicPath = image.slice('drafts/'.length);
    assert.equal(git.files.get(publicPath), git.files.get(image));
    assert.ok(git.read('posts/hello.md').toString().includes('../' + publicPath));
    assert.ok(!git.read('posts/hello.md').toString().includes('drafts/assets/'));
    assert.equal(await review.locator('.markazor-deployment a').first().getAttribute('href'), 'https://github.com/author/site/commit/' + git.head);
    git.conclusion = 'failure';
    await button(review, 'Check deployment').click();
    await review.getByText('Deployment workflow failed', { exact: true }).waitFor();
    git.conclusion = 'success';
    await button(review, 'Check deployment').click();
    await review.getByText('Deployment status unknown', { exact: true }).waitFor();
    git.live = true;
    await button(review, 'Check deployment').click();
    await review.getByText('Live on the production site', { exact: true }).waitFor();
    assert.equal(await state.textContent(), 'Live on the production site');
    assert.equal(git.commits, 2, 'Checking status must never resubmit a write');
  } catch (error) {
    const screens = await Promise.all(context.pages().map(page => page.locator('body').innerText().catch(() => 'closed')));
    throw new Error([error.message, ...errors, ...git.unexpected, ...git.requests.slice(-10), ...screens].join('\n'), { cause: error });
  }
});
