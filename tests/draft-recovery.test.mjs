import assert from 'node:assert/strict';
import { test } from 'node:test';
import { readFile } from 'node:fs/promises';
import { createRequire } from 'node:module';

const require = createRequire(new URL('../src/Markazor/package.json', import.meta.url));
const { chromium, firefox, webkit } = require('playwright');

for (const engine of [chromium, firefox, webkit]) {
  test(engine.name() + ': recovery isolates accounts, targets, tabs and revisions and survives a reload', async t => {
    const browser = await engine.launch();
    t.after(() => browser.close());
    const context = await browser.newContext();
    await context.route('http://localhost/**', async route => {
      const path = new URL(route.request().url()).pathname;
      if (['/markazor-draft-recovery.js', '/markazor-editor-assets.js'].includes(path)) {
        const body = await readFile(new URL('../src/Markazor/wwwroot' + path, import.meta.url));
        return route.fulfill({ body, contentType: 'text/javascript' });
      }
      return route.fulfill({ body: '<title>Recovery</title>', contentType: 'text/html' });
    });
    const first = await context.newPage();
    const second = await context.newPage();
    const open = async page => {
      await page.goto('http://localhost/');
      await page.evaluate(async () => {
        window.drafts = await import('/markazor-draft-recovery.js');
        window.assets = await import('/markazor-editor-assets.js');
        window.scope = '1/owner/site/main';
        window.image = 'drafts/assets/original.png';
        window.data = (title, pendingImages = []) => JSON.stringify({ title, body: '正文', path: 'drafts/' + title + '.md', pendingImages });
      });
    };
    await open(first);
    await open(second);
    assert.equal(await first.evaluate(async () => {
      assets.createObjectUrl('/' + image, 'image/png', new Uint8Array([255, 0, 10]));
      const result = await drafts.saveDraft(scope, 'a', 1, data('first', [image]));
      assets.revokeAllObjectUrls();
      return result;
    }), 'saved');
    await open(first);
    assert.deepEqual(await first.evaluate(async () => [...await drafts.readImage(scope, 'a', 1, image)]), [255, 0, 10]);
    for (const target of ['2/owner/site/main', '1/owner/blog/main', '1/owner/site/trunk']) {
      assert.equal(await second.evaluate(target => drafts.listDrafts(target), target), '[]');
      assert.equal(await second.evaluate(target => drafts.readDraft(target, 'a', 1), target), null);
    }
    await second.evaluate(() => drafts.saveDraft(scope, 'b', 1, data('first')));
    await first.evaluate(() => drafts.saveDraft(scope, 'a', 3, data('renamed')));
    assert.equal(await second.evaluate(() => drafts.saveDraft(scope, 'a', 2, data('late'))), 'stale');
    assert.equal(await second.evaluate(() => drafts.removeDraft(scope, 'a', 1)), false);
    assert.equal(await second.evaluate(() => drafts.readDraft(scope, 'a', 1)), null);
    await second.evaluate(() => drafts.saveDraft(scope, 'restored', 1, data('copy'), 'a', 1));
    const list = () => second.evaluate(async () => JSON.parse(await drafts.listDrafts(scope)));
    assert.deepEqual((await list()).map(item => item.path).sort(), ['drafts/copy.md', 'drafts/first.md', 'drafts/renamed.md']);
    await second.evaluate(() => drafts.saveDraft(scope, 'restored', 2, data('recovered'), 'b', 1));
    assert.deepEqual((await list()).map(item => item.id).sort(), ['a', 'restored']);
    assert.equal(await first.evaluate(() => drafts.removeDraft(scope, 'a', 3)), true);
    assert.equal(await first.evaluate(() => drafts.saveDraft(scope, 'missing', 1, data('missing', [image]))), 'missing');
    assert.equal((await list()).find(item => item.id === 'missing').missingImages, 1);
    assert.equal(await first.evaluate(() => drafts.readImage(scope, 'missing', 1, image)), null);
    const quota = await second.evaluate(async () => {
      const transaction = IDBDatabase.prototype.transaction;
      try {
        IDBDatabase.prototype.transaction = () => { throw new DOMException('Full', 'QuotaExceededError'); };
        return await drafts.saveDraft(scope, 'restored', 3, data('too large'));
      } finally {
        IDBDatabase.prototype.transaction = transaction;
      }
    });
    assert.equal(quota, 'quota');
    assert.equal(await first.evaluate(async () => JSON.parse(await drafts.readDraft(scope, 'restored', 2)).title), 'recovered');
  });
}
