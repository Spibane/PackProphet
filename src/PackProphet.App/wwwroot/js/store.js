// localStorage bridge. The collection is ~50 KB and a few thousand logged packs ~300 KB,
// comfortably inside the ~5 MB budget, so IndexedDB interop buys nothing here.
// Throws when site data is blocked, on purpose: the caller reads that as "no storage" and says
// so, where a null would look like an ordinary first run.
export function load(key) {
    return localStorage.getItem(key);
}

export function save(key, value) {
    if (wiped) return true;   // a debounced save landing between wipe() and the reload
    try { localStorage.setItem(key, value); return true; }
    catch (e) {
        // Quota exceeded is the one failure the user must hear about, since it means their
        // edits are NOT being kept.
        if (window.diagShow) window.diagShow('storage', e && e.message ? e.message : String(e));
        return false;
    }
}

let wiped = false;

/// Erase everything this app keeps on the device -- collection, settings, sync pairing -- and
/// reload into a first run. The pagehide flush is dropped first, or it would write the state back.
export function wipe() {
    wiped = true;
    window.ppPersist?.unregister();
    try { localStorage.clear(); sessionStorage.clear(); } catch { /* storage blocked: nothing kept */ }
    location.replace(document.baseURI);
}

export function remove(key) {
    try { localStorage.removeItem(key); } catch { /* nothing to do */ }
}

/// Hand the user a file — a state backup, or a collection as CSV. The type is passed in
/// rather than assumed, since those two are not the same. Nothing here ever leaves the device.
export function download(filename, text, mime) {
    const blob = new Blob([text], { type: mime || 'application/json' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url; a.download = filename;
    document.body.appendChild(a); a.click();
    document.body.removeChild(a);
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}
