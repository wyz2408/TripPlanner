// Browser storage: projects live in IndexedDB, keyed by project id. When IndexedDB is unavailable
// (private windows, blocked site data) the app keeps working in memory and says so.
window.TripStore = (() => {
  'use strict';
  const DB = 'trip-planner-web', STORE = 'projects';
  let db = null, memory = new Map();
  const wrap = req => new Promise((ok, fail) => { req.onsuccess = () => ok(req.result); req.onerror = () => fail(req.error); });

  async function open() {
    try {
      const req = indexedDB.open(DB, 1);
      req.onupgradeneeded = () => req.result.createObjectStore(STORE, { keyPath: 'id' });
      db = await wrap(req);
      return true;
    } catch { db = null; return false; }
  }
  const tx = mode => db.transaction(STORE, mode).objectStore(STORE);
  async function all() {
    const list = db ? await wrap(tx('readonly').getAll()) : [...memory.values()];
    // Unversioned browser records were written by the v5 editor. Upgrade the
    // copy returned to the editor; its next save writes a versioned record.
    for (const rec of list) if (rec.version == null) {
      rec.project = TripModel.read(JSON.stringify({ format: 'trip-planner', version: 5, project: rec.project }));
      rec.version = 6;
    }
    return list.sort((a, b) => b.updated - a.updated);
  }
  async function put(project) {
    const rec = { id: project.id, version: 6, project, updated: Date.now() };
    if (db) await wrap(tx('readwrite').put(rec)); else memory.set(rec.id, rec);
    return rec;
  }
  async function remove(id) { if (db) await wrap(tx('readwrite').delete(id)); else memory.delete(id); }
  const pref = {
    get(key, fallback = null) { try { return JSON.parse(localStorage.getItem('trip.' + key)) ?? fallback; } catch { return fallback; } },
    set(key, value) { try { localStorage.setItem('trip.' + key, JSON.stringify(value)); } catch { /* per-viewer convenience only */ } },
  };
  return { open, all, put, remove, pref, get persistent() { return !!db; } };
})();
