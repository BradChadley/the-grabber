// The Grabber's extension. It keeps one line open to The Grabber on this PC, and does what it is asked there: hand over
// the cookies of one site the user lets it see, or open a tab. It looks at nothing by itself and sends nothing anywhere else.
const HOST = '@HOST@', VERSION = '@VERSION@';
let port = null, askTab = null, asking = null, visitTab = null, watching = null, soon = null;
const given = new Map();   // sites handed over, until their cookies change
const wakeTabs = new Set();

const brands = (navigator.userAgentData?.brands ?? []).map(b => b.brand).join(' ');
const browser = /Edge/.test(brands) ? 'edge' : /Brave/.test(brands) || navigator.brave ? 'brave' : 'chrome';

function send(m) { try { port?.postMessage(m); } catch { } }
// Which of the browser's profiles this is: a number made up once, so The Grabber always asks the same one.
let who = null;
const profile = () => who ??= chrome.storage.local.get('profile').then(async ({ profile }) => {
  if (!profile) await chrome.storage.local.set({ profile: profile = crypto.randomUUID() });
  return profile;
});
async function hello() {
  const mine = await profile();
  const { origins = [] } = await chrome.permissions.getAll();
  await wish();
  send({ hello: VERSION, browser, profile: mine, origins, wanted, pressed });
}
function connect() {
  if (port) return;
  let mine;
  try { mine = port = chrome.runtime.connectNative(HOST); } catch { again(); return; }
  mine.onMessage.addListener(m => { heard(m).catch(() => { }); });
  mine.onDisconnect.addListener(() => { void chrome.runtime.lastError; if (port === mine) port = null; again(); });
  hello();
}
// The Grabber's helper ended (an update, an uninstall): tried again in a minute, and then every few.
function again() { chrome.alarms.create('again', { delayInMinutes: 1, periodInMinutes: 5 }); }
chrome.alarms.onAlarm.addListener(() => { if (port) chrome.alarms.clear('again'); else connect(); });
chrome.runtime.onStartup.addListener(connect);
// Put in just now, or its icon pressed, in the profile the user is in: this is the one The Grabber is to use, if it is
// being set up. Said with every hello for ten minutes, or until The Grabber has taken it.
let wanted = 0, pressed = false;
async function wish() { if (wanted) return; const s = await chrome.storage.local.get(['wanted', 'pressed']); if (!wanted) { wanted = s.wanted ?? 0; pressed = s.pressed ?? false; } }
async function want(icon = false) { await chrome.storage.local.set({ wanted: wanted = Date.now(), pressed: pressed = icon }); connect(); await hello(); }
chrome.runtime.onInstalled.addListener(({ reason }) => { if (reason === 'install') want(); else connect(); });
chrome.action.onClicked.addListener(() => { want(true); });
// Switched on again (the worker is put in anew then, and at no ordinary start of the browser): the same, unless it was
// The Grabber that had it load itself anew.
self.addEventListener('install', () => {
  chrome.storage.local.get('reloaded').then(({ reloaded = 0 }) => { if (Date.now() - reloaded > 30000) return want(); connect(); }).catch(() => { });
});
chrome.permissions.onAdded.addListener(() => { connect(); hello(); });
chrome.permissions.onRemoved.addListener(() => { connect(); hello(); });

async function heard(m) {
  switch (m.op) {
    case 'cookies': {
      if (!await chrome.permissions.contains({ origins: m.patterns })) { send({ id: m.id, denied: true }); return; }
      const all = (await chrome.cookies.getAll({ domain: m.site })).filter(c => covers(m, c.domain));
      given.set(m.site, m);
      const cookies = all.map(c => ({ domain: c.domain, path: c.path, name: c.name, value: c.value, secure: c.secure, httpOnly: c.httpOnly, session: c.session, expirationDate: c.expirationDate }));
      send({ id: m.id, cookies });
      return;
    }
    case 'ask': {
      { const t = askTab; askTab = asking = null; await close(t); }
      asking = { site: m.site, patterns: m.patterns, name: m.name };
      askTab = await show(chrome.runtime.getURL('page.html#ask'));
      return;
    }
    case 'visit': {
      if (!/^https?:\/\//.test(m.url)) return;
      watching = m;
      visitTab = await show(m.url);
      return;
    }
    case 'show': { const t = askTab ?? visitTab; if (t != null) await front(t); return; }
    case 'quiet': { watching = visitTab = asking = null; const t = askTab; askTab = null; await close(t); return; }
    case 'forget': { try { await chrome.permissions.remove({ origins: m.patterns }); } catch { } return; }
    case 'done': { for (const t of wakeTabs) await close(t); wakeTabs.clear(); return; }
    case 'taken': { wanted = 1; await chrome.storage.local.set({ wanted }); await hello(); return; }
    case 'reload': { await chrome.storage.local.set({ reloaded: Date.now() }); chrome.runtime.reload(); return; }
  }
}

async function show(url) {
  const normal = await chrome.windows.getLastFocused({ windowTypes: ['normal'] }).catch(() => null);
  if (!normal || normal.incognito) { const w = await chrome.windows.create({ url, focused: true }); return w.tabs?.[0]?.id ?? null; }
  const t = await chrome.tabs.create({ windowId: normal.id, url, active: true });
  await chrome.windows.update(normal.id, { focused: true });
  return t.id;
}
async function front(id) { try { const t = await chrome.tabs.update(id, { active: true }); await chrome.windows.update(t.windowId, { focused: true }); } catch { } }
async function close(id) { if (id != null) try { await chrome.tabs.remove(id); } catch { } }

chrome.tabs.onRemoved.addListener(id => {
  wakeTabs.delete(id);
  if (id === visitTab) { const site = watching?.site; visitTab = watching = null; if (site) send({ refused: site }); return; }
  if (id !== askTab) return;
  askTab = null;
  const was = asking; asking = null;
  if (was) chrome.permissions.contains({ origins: was.patterns }).then(yes => { if (!yes) send({ refused: was.site }); });
});
// A site being signed in to sets many cookies in a moment: they are told of once, when it has been quiet for a while.
function covers(m, domain) {
  const d = domain.replace(/^\./, '');
  return d === m.site || (m.whole ? d.endsWith('.' + m.site) : d === 'www.' + m.site);
}
chrome.cookies.onChanged.addListener(({ cookie, removed }) => {
  for (const [site, m] of given) if (covers(m, cookie.domain)) { given.delete(site); send({ moved: site }); }
  if (!watching || removed || !covers(watching, cookie.domain)) return;
  const was = watching;
  clearTimeout(soon); soon = setTimeout(() => { if (watching === was) send({ changed: was.site }); }, 1200);
});

// What the extension's own page says.
chrome.runtime.onMessage.addListener((m, from, answer) => {
  if (from.id !== chrome.runtime.id) return;
  if (m.page === 'wake') {
    if (from.tab) wakeTabs.add(from.tab.id);
    const had = !!port;
    connect();
    // Normally The Grabber says when it is done. If it is not there to say so, the tab does not stay.
    setTimeout(() => { wakeTabs.delete(from.tab?.id); close(from.tab?.id); }, had ? 1500 : 10000);
    if (had) hello();
  }
  if (m.page === 'ask') answer(asking);
  if (m.page === 'yes') { const t = askTab; askTab = asking = null; hello().then(() => close(t)); }
});
