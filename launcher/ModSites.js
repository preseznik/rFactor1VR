// rFactor 1 VR, Get mods (ModSites.cs): on the pages of the mod sites the launcher knows, an Install
// button beside each mod archive. A click tells the launcher that the download it starts is meant to be
// installed, then follows the site's own link, so the site works as it always does (its sign-in, its
// mirrors, its counters). Nothing else is sent, and the launcher still asks before installing anything.
// Only what the page already loaded is read: no requests of its own.
(() => {
  const config = /*CONFIG*/null;
  if (!config || !window.chrome || !window.chrome.webview || window.top !== window || window.__rf1vrGetMods) return;
  window.__rf1vrGetMods = true;
  const here = location.host.toLowerCase();
  const site = config.sites.find(s => (here === s.host || here.endsWith('.' + s.host)) && location.pathname.startsWith(s.path));
  if (!site) return;
  let installed = new Set((config.installed || []).map(n => String(n).toLowerCase()));

  const archive = /\.(zip|rar|7z)$/i;
  const target = a => { try { return new URL(a.getAttribute('href'), location.href); } catch (e) { return null; } };
  const fileName = u => { const last = u.pathname.split('/').pop() || ''; try { return decodeURIComponent(last); } catch (e) { return last; } };
  const text = element => (element && element.textContent || '').replace(/\s+/g, ' ').trim();
  const links = test => Array.from(document.querySelectorAll('a[href]')).map(a => ({ a, u: target(a) })).filter(x => x.u && /^https?:$/.test(x.u.protocol) && test(x.u));

  // Each reader finds the links to mark and the name to show and match them by.
  const readers = {
    // Links straight to a .zip, .rar or .7z: Classic Motorsport Hub's repository and release pages, and
    // archives linked on the other sites' pages.
    files: () => links(u => archive.test(u.pathname)).map(x => ({ link: x.a, name: fileName(x.u) })),
    // OverTake (XenForo resources): a resource's Download button (/downloads/<name>.<id>/download, with
    // ?file= for one of several files) leads to the file or to where it is hosted.
    overtake: () => links(u => /\/downloads\/[^\/]+\.\d+\/download\/?$/.test(u.pathname))
      .map(x => ({ link: x.a, name: text(document.querySelector('.p-title-value')) || text(document.querySelector('h1')) || document.title })),
    // ModDB: a file's Download now (/downloads/start/<id>) and the mirrors that page offers (/downloads/mirror/<id>/…),
    // named by the file page's Filename row, else by its heading ("<name> file - rFactor").
    moddb: () => links(u => /\/downloads\/(start|mirror)\/\d+/.test(u.pathname)).map(x => ({ link: x.a, name: moddbName() })),
  };
  const moddbName = () => {
    const label = Array.from(document.querySelectorAll('h5')).find(h => /^\s*filename\s*$/i.test(h.textContent));
    const file = label && label.parentElement && text(label.parentElement.querySelector('.summary'));
    return file || text(document.querySelector('h1')).replace(/\s+file\s+-\s+.*$/i, '') || document.title.replace(/\s*-\s*Mod\s?DB\s*$/i, '');
  };

  const style = 'all:initial;display:inline-block;margin:0 0 0 8px;padding:2px 10px;border-radius:4px;color:#fff;cursor:pointer;' +
                'font:600 12px/18px "Segoe UI",system-ui,sans-serif;vertical-align:middle;white-space:nowrap;';
  const show = button => {
    const done = installed.has(String(button.dataset.name).toLowerCase());
    button.textContent = done ? '✓ Installed' : 'Install';
    button.title = done ? 'Installed with rFactor 1 VR. Click to download and install it again.' : 'Download and install it with rFactor 1 VR';
    button.style.cssText = style + 'background:' + (done ? '#2f8a4e' : '#1f7ae0') + ';';
  };
  const mark = ({ link, name }) => {
    if (!name || link.dataset.rf1vr || link.closest('.rf1vr-install')) return;
    link.dataset.rf1vr = '1';
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'rf1vr-install';
    button.dataset.name = name;
    show(button);
    button.addEventListener('click', e => {
      e.preventDefault();
      e.stopPropagation();
      window.chrome.webview.postMessage({ type: 'install', name });
      link.click();
    });
    link.insertAdjacentElement('afterend', button);
  };
  const scan = () => {
    for (const reader of [readers[site.reader], readers.files]) if (reader) for (const item of reader()) mark(item);
  };

  // Pages that build their lists as they go (the repository's file list) are read again when they change.
  let waiting = 0;
  const later = () => { if (!waiting) waiting = setTimeout(() => { waiting = 0; scan(); }, 250); };
  const start = () => { scan(); new MutationObserver(later).observe(document.documentElement, { childList: true, subtree: true }); };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();

  window.chrome.webview.addEventListener('message', e => {
    const message = e.data;
    if (!message || message.type !== 'installed' || !Array.isArray(message.names)) return;
    installed = new Set(message.names.map(n => String(n).toLowerCase()));
    document.querySelectorAll('.rf1vr-install').forEach(show);
  });
})();
