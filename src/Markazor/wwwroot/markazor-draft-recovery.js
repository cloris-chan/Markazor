import { getImageBytes } from './markazor-editor-assets.js';

const storeName = 'drafts';
let connection;

function openDatabase() {
  if (connection) return connection;
  connection = new Promise((resolve, reject) => {
    const request = indexedDB.open('markazor-studio-recovery', 1);
    request.onupgradeneeded = () => {
      const drafts = request.result.createObjectStore(storeName, { keyPath: ['scope', 'id'] });
      request.result.createObjectStore('images');
      drafts.createIndex('scope', 'scope');
    };
    request.onerror = () => reject(request.error);
    request.onblocked = () => reject(new Error('Recovery database is busy in another tab.'));
    request.onsuccess = () => {
      const db = request.result;
      db.onversionchange = () => { db.close(); connection = undefined; };
      resolve(db);
    };
  }).catch(error => { connection = undefined; throw error; });
  return connection;
}

// Resolve only after commit. A request can succeed and its transaction still fail (e.g. quota).
async function transact(mode, start) {
  const db = await openDatabase();
  return new Promise((resolve, reject) => {
    const tx = db.transaction([storeName, 'images'], mode);
    let result;
    tx.oncomplete = () => resolve(result);
    tx.onabort = () => reject(tx.error || new Error('Local save was aborted.'));
    start(tx.objectStore(storeName), value => { result = value; });
  });
}

export async function listDrafts(scope) {
  const rows = await transact('readonly', (store, done) => {
    const request = store.index('scope').getAll(scope);
    request.onsuccess = () => done(request.result.map(({ id, revision, path, title, savedAtUtc, missingImages }) =>
      ({ id, revision, path, title, savedAtUtc, missingImages })));
  });
  rows.sort((a, b) => b.savedAtUtc.localeCompare(a.savedAtUtc));
  return JSON.stringify(rows);
}

function removeIfUnchanged(store, scope, id, revision, done) {
  const request = store.get([scope, id]);
  request.onsuccess = () => {
    const matches = request.result?.revision === revision;
    if (matches) {
      const images = store.transaction.objectStore('images');
      for (const path of request.result.imagePaths) images.delete([scope, id, path]);
      store.delete([scope, id]);
    }
    done(matches);
  };
}

// Each editing session has its own id. A restored snapshot can replace only the
// exact version offered for recovery, never a newer edit made in its source tab.
export async function saveDraft(scope, id, revision, json, sourceId, sourceRevision) {
  const { path, title, pendingImages } = JSON.parse(json);
  const bytes = new Map();
  for (const path of pendingImages) {
    const content = getImageBytes('/' + path);
    if (content?.byteLength) bytes.set(path, content);
  }
  const missingImages = pendingImages.length - bytes.size;
  try {
    return await transact('readwrite', (store, done) => {
      const request = store.get([scope, id]);
      request.onsuccess = () => {
        if (request.result?.revision >= revision) return done('stale');
        // Content-hashed images are immutable. Keep the bytes in a separate store
        // so typing and listing drafts never copy multi-megabyte values.
        const images = store.transaction.objectStore('images');
        const previous = new Set(request.result?.imagePaths);
        for (const [path, content] of bytes) {
          if (!previous.has(path)) images.put(content, [scope, id, path]);
        }
        for (const path of previous) {
          if (!bytes.has(path)) images.delete([scope, id, path]);
        }
        store.put({ scope, id, revision, json, path, title, savedAtUtc: new Date().toISOString(), imagePaths: [...bytes.keys()], missingImages });
        if (sourceId && sourceId !== id) removeIfUnchanged(store, scope, sourceId, sourceRevision, () => {});
        done(missingImages ? 'missing' : 'saved');
      };
    });
  } catch (error) {
    if (error.name === 'QuotaExceededError') return 'quota';
    throw error;
  }
}

export function removeDraft(scope, id, revision) {
  return transact('readwrite', (store, done) => removeIfUnchanged(store, scope, id, revision, done));
}

function readVersion(scope, id, revision) {
  return transact('readonly', (store, done) => {
    const request = store.get([scope, id]);
    request.onsuccess = () => done(request.result?.revision === revision ? request.result : null);
  });
}

export async function readDraft(scope, id, revision) {
  return (await readVersion(scope, id, revision))?.json ?? null;
}

export function readImage(scope, id, revision, path) {
  return transact('readonly', (store, done) => {
    const request = store.get([scope, id]);
    request.onsuccess = () => {
      if (request.result?.revision !== revision) return done(null);
      const image = store.transaction.objectStore('images').get([scope, id, path]);
      image.onsuccess = () => done(image.result ?? null);
    };
  });
}
