// Liest STEP mit occt-import-js im Hintergrund (0.54.1). Anders als der mitgelieferte Worker meldet dieser Fehler an die
// Seite zurueck: Bei zu grossen Modellen scheitert die Speicheranforderung von WebAssembly, und ohne Meldung wartete die
// Ansicht ewig (Praxistest BV TAXI NAGEL, 586 MB).
importScripts('./lib/occt-import-js.js');

function fail(e) {
  // C++-Ausnahme aus OpenCascade (Praxistest 586 MB: kam nach 7 min) - bei grossen Modellen praktisch immer Speichermangel
  if (typeof WebAssembly.Exception === 'function' && (e instanceof WebAssembly.Exception || e?.reason instanceof WebAssembly.Exception)) {
    postMessage({ error: 'Speicher reicht nicht (interner Fehler in OpenCascade beim Lesen)' });
    return;
  }
  const text = (e && (e.message || e.reason?.message)) || String(e?.reason ?? e);
  postMessage({ error: /memory|allocat|OOM|Aborted/i.test(text) ? 'Speicher reicht nicht (' + text + ')' : text });
}

self.addEventListener('unhandledrejection', ev => fail(ev.reason ?? ev));
self.addEventListener('error', ev => fail(ev.error ?? ev.message));

onmessage = async ev => {
  try {
    const occt = await occtimportjs({ locateFile: p => './lib/' + p, onAbort: what => fail(what) });
    const result = occt.ReadFile(ev.data.format, ev.data.buffer, ev.data.params);
    postMessage({ result });
  } catch (e) {
    fail(e);
  }
};
