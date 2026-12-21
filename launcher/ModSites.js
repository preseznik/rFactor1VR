// rFactor 1 VR, Get mods (ModSites.cs): on the pages of the mod sites the launcher knows, an Install
// button beside each mod archive, and the list of the mods on the page for the launcher's own list
// beside it (their names, details and descriptions, as the page shows them). An Install click tells the
// launcher that the download it starts is meant to be installed, then follows the site's own link, so
// the site works as it always does (its sign-in, its mirrors, its counters). The launcher's list can
// have the page scroll to a mod or send the list again; nothing else. The launcher still asks before
// installing anything. Only what the page already loaded is read: no requests of its own.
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
  const decode = part => { try { return decodeURIComponent(part); } catch (e) { return part; } };
  const fileName = u => decode(u.pathname.split('/').pop() || '');
  const clean = s => String(s || '').replace(/\s+/g, ' ').trim();
  const text = element => clean(element && element.textContent);
  const cut = (s, n) => (s = clean(s)).length > n ? s.slice(0, n - 1).trimEnd() + '…' : s;
  // An element's own words, without its muted parts (XenForo's version), labels and our buttons.
  const own = element => {
    if (!element) return '';
    const copy = element.cloneNode(true);
    copy.querySelectorAll('.u-muted, .label, .rf1vr-install').forEach(e => e.remove());
    return text(copy);
  };
  // The words under an element, leaving out scripts, our buttons and (skip) one part of it.
  const words = (element, skip) => {
    const parts = [];
    const walk = document.createTreeWalker(element, NodeFilter.SHOW_TEXT);
    for (let node = walk.nextNode(); node; node = walk.nextNode()) {
      const parent = node.parentElement;
      if (parent && !parent.closest('.rf1vr-install, script, style, noscript') && !(skip && skip.contains(node))) parts.push(node.nodeValue);
    }
    return clean(parts.join(' '));
  };
  const links = (test, root) => Array.from((root || document).querySelectorAll('a[href]')).map(a => ({ a, u: target(a) }))
    .filter(x => x.u && /^https?:$/.test(x.u.protocol) && test(x.u));
  // Label and value pairs: XenForo's <dl class="pairs"><dt>Downloads</dt><dd>1,323</dd></dl>.
  const pairs = (root, wanted) => Array.from(root.querySelectorAll('dl.pairs'))
    .map(dl => [text(dl.querySelector('dt')), text(dl.querySelector('dd'))]).filter(p => p[0] && p[1] && wanted.includes(p[0]));
  const sizePattern = /(\d+(?:[.,]\d+)?)\s*(bytes|[kmgt]i?b)\b/i;
  const datePattern = /\b(\d{4}-\d{2}-\d{2}|\d{1,2}[\/.]\d{1,2}[\/.]\d{2,4})\b/;
  const sizeIn = s => { const m = sizePattern.exec(s); return m ? m[1] + ' ' + (m[2].toLowerCase() === 'bytes' ? 'bytes' : m[2][0].toUpperCase() + m[2].slice(1, -1) + 'B') : ''; };
  const dateIn = (root, s) => {
    const time = root && root.querySelector('time');
    if (time) return clean(time.getAttribute('data-date') || time.textContent);
    const m = datePattern.exec(s);
    return m ? m[1] : '';
  };
  // The part of the page that is about one archive link: its list item or table row, else its parents up
  // to the one that also holds another archive.
  const around = link => {
    let best = link.parentElement || link;
    for (let box = best, level = 0; box && box !== document.body && level < 6; box = box.parentElement, ++level) {
      if (links(u => archive.test(u.pathname), box).length > 1) break;
      best = box;
      if (box.matches('li, tr, article')) break;
    }
    return best;
  };

  // Each reader finds the mods on a page: downloads (an Install button beside the link) and, on lists of
  // mods, the mods' own pages (opened from the launcher's list).
  const readers = {
    // Direct archive links in Mirafiori's directories and on the other sites' pages.
    files: () => links(u => archive.test(u.pathname)).map(x => {
      const box = around(x.a);
      let about = words(box, x.a);
      // Apache directory listings use a timestamp and a compact size such as "2009-02-01 08:27 8.6M".
      about = about.replace(/^(\d{4}-\d{2}-\d{2}) \d{2}:\d{2} (\d+(?:\.\d+)?)([KMGT])$/, '$1 $2 $3B');
      const size = sizeIn(about), date = dateIn(box, about);
      const info = [];
      if (size) info.push(['Size', size]);
      if (date) info.push(['Date', date]);
      const folder = x.u.pathname.split('/').slice(0, -1).filter(Boolean).map(decode).join(' / ');
      if (folder) info.push(['Folder', folder]);
      about = clean(about.replace(sizePattern, '').replace(datePattern, ''));
      return { link: x.a, kind: 'download', name: fileName(x.u), info, about: about.length > 2 ? about : '' };
    }),
    // OverTake (XenForo resources): a resource's Download button (/downloads/<name>.<id>/download, with
    // ?file= for one of several files) leads to the file or to where it is hosted. Lists of resources
    // (categories, tags, searches) name each resource with its details.
    overtake: () => {
      const items = [];
      const title = document.querySelector('.p-title-value');
      const downloads = links(u => /\/downloads\/[^\/]+\.\d+\/download\/?$/.test(u.pathname));
      if (downloads.length) {
        const info = [];
        const version = text(title && title.querySelector('.u-muted'));
        if (version) info.push(['Version', version]);
        info.push(...pairs(document, ['Author', 'Downloads', 'File size', 'Views', 'First release', 'Last update']));
        const name = own(title) || own(document.querySelector('h1')) || document.title;
        const about = text(document.querySelector('.bbWrapper'));
        for (const x of downloads) items.push({ link: x.a, kind: 'download', name, info, about });
      }
      for (const row of document.querySelectorAll('.structItem--resource, li.block-row')) {
        const link = Array.from(row.querySelectorAll('.structItem-title a[href], .contentRow-title a[href]'))
          .find(a => { const u = target(a); return u && /\/downloads\/[^\/]+\.\d+\/?$/.test(u.pathname); });
        if (!link) continue; // advertisements and other rows
        const info = [];
        const version = text(link.parentElement.querySelector('.u-muted'));
        if (version) info.push(['Version', version]);
        const author = clean(row.getAttribute('data-author'));
        if (author) info.push(['Author', author]);
        const stars = row.querySelector('.ratingStars[title]');
        if (stars) {
          const count = text(row.querySelector('.ratingStarsRow-text'));
          info.push(['Rating', clean(stars.getAttribute('title')).replace(/\s*star\(s\)\s*$/i, ' of 5') + (count ? ' (' + count + ')' : '')]);
        }
        info.push(...pairs(row, ['Downloads', 'File size', 'Updated']));
        const released = row.querySelector('.structItem-startDate time, .contentRow-minor time');
        if (released) info.push(['Released', clean(released.getAttribute('data-date') || released.textContent)]);
        const category = Array.from(row.querySelectorAll('.contentRow-minor li')).find(li => /^Category:/.test(text(li)));
        if (category) info.push(['Category', text(category).replace(/^Category:\s*/, '')]);
        items.push({ link, kind: 'page', name: own(link.parentElement) || text(link), info, about: text(row.querySelector('.structItem-resourceTagLine, .contentRow-snippet')) });
      }
      return items;
    },
    // ModDB: a file's Download now (/downloads/start/<id>) and the mirrors that page offers (/downloads/mirror/<id>/…),
    // named by the file page's Filename row, else by its heading ("<name> file - rFactor"). Lists of files
    // name each file with its date and category.
    moddb: () => {
      const items = [];
      const fields = Array.from(document.querySelectorAll('.row')).filter(r => r.querySelector(':scope > h5') && r.querySelector(':scope > .summary'));
      const field = label => { const r = fields.find(r => text(r.querySelector(':scope > h5')).toLowerCase() === label.toLowerCase()); return r ? text(r.querySelector(':scope > .summary')) : ''; };
      const downloads = links(u => /\/downloads\/(start|mirror)\/\d+/.test(u.pathname));
      if (downloads.length) {
        const heading = text(document.querySelector('h1')).replace(/\s+file\s+-\s+.*$/i, '');
        const name = field('Filename') || heading || document.title.replace(/\s*-\s*Mod\s?DB\s*$/i, '');
        const info = ['Category', 'Uploader', 'Credits', 'Added', 'Size', 'Downloads'].map(label => [label, field(label)]).filter(p => p[1]);
        if (heading && heading !== name) info.unshift(['Title', heading]);
        const about = text(document.querySelector('#downloadsummary'));
        for (const x of downloads) items.push({ link: x.a, kind: 'download', name, info, about });
      }
      for (const row of document.querySelectorAll('.row.rowcontent')) {
        const link = row.querySelector('h4 a[href]');
        const u = link && target(link);
        if (!u || !/\/downloads\/[^\/]+\/?$/.test(u.pathname)) continue;
        const info = [];
        const date = text(row.querySelector('.date time, time'));
        if (date) info.push(['Added', date]);
        const sub = row.querySelector('.subheading');
        if (sub) {
          const mod = text(sub.querySelector('a'));
          const category = clean(text(sub).replace(mod, ''));
          if (mod && mod !== text(link)) info.push(['Mod', mod]);
          if (category) info.push(['Category', category]);
        }
        const about = text(Array.from(row.querySelectorAll('p')).find(p => !p.classList.contains('filtersearch')));
        items.push({ link, kind: 'page', name: text(link), info, about });
      }
      return items;
    },
  };

  const style = 'all:initial;display:inline-block;margin:0 0 0 8px;padding:2px 10px;border-radius:4px;color:#fff;cursor:pointer;' +
                'font:600 12px/18px "Segoe UI",system-ui,sans-serif;vertical-align:middle;white-space:nowrap;';
  const paint = button => {
    const done = installed.has(String(button.dataset.name).toLowerCase());
    button.textContent = done ? '✓ Installed' : 'Install';
    button.title = done ? 'Installed with rFactor 1 VR. Click to download and install it again.' : 'Download and install it with rFactor 1 VR';
    button.style.cssText = style + 'background:' + (done ? '#2f8a4e' : '#1f7ae0') + ';';
  };
  const install = (link, name) => {
    window.chrome.webview.postMessage({ type: 'install', name });
    link.click();
  };
  const mark = ({ link, name }) => {
    if (link.dataset.rf1vr) return;
    link.dataset.rf1vr = '1';
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'rf1vr-install';
    button.dataset.name = name;
    paint(button);
    button.addEventListener('click', e => {
      e.preventDefault();
      e.stopPropagation();
      install(link, name);
    });
    link.insertAdjacentElement('afterend', button);
  };
  // Where the launcher's list points: the part of the page a mod is in, outlined for a moment.
  const point = link => {
    const box = link.closest('li, tr, .structItem, .block-row, .row') || link;
    box.scrollIntoView({ block: 'center', behavior: 'smooth' });
    const outline = box.style.outline, offset = box.style.outlineOffset;
    box.style.outline = '3px solid #1f7ae0';
    box.style.outlineOffset = '2px';
    setTimeout(() => { box.style.outline = outline; box.style.outlineOffset = offset; }, 1600);
  };

  let nextId = 0, sent = null;
  let found = [];
  const byId = new Map();
  const send = () => window.chrome.webview.postMessage({ type: 'found', items: found });
  const scan = () => {
    const list = [], seen = new Set(), pages = new Set();
    byId.clear();
    for (const reader of [readers[site.reader], readers.files]) if (reader) for (const item of reader()) {
      const u = target(item.link);
      if (!item.name || !u || seen.has(item.link) || item.link.closest('.rf1vr-install')) continue;
      seen.add(item.link);
      if (item.kind === 'page') { if (pages.has(u.href)) continue; pages.add(u.href); }
      else mark(item);
      const id = item.link.dataset.rf1vrId || (item.link.dataset.rf1vrId = String(++nextId));
      byId.set(id, item);
      list.push({ id, kind: item.kind, name: cut(item.name, 200), url: u.href,
                  info: item.info.filter(p => p[0] && p[1]).slice(0, 12).map(p => [cut(p[0], 40), cut(p[1], 200)]), about: cut(item.about, 400) });
    }
    found = list;
    const json = JSON.stringify(list);
    if (json !== sent) { sent = json; send(); }
  };

  // Pages that build their lists as they go (the repository's file list) are read again when they change.
  let waiting = 0;
  const later = () => { if (!waiting) waiting = setTimeout(() => { waiting = 0; scan(); }, 250); };
  const start = () => { scan(); new MutationObserver(later).observe(document.documentElement, { childList: true, subtree: true }); };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();

  window.chrome.webview.addEventListener('message', e => {
    const message = e.data;
    if (!message) return;
    const item = message.id === undefined ? null : byId.get(String(message.id));
    if (message.type === 'installed' && Array.isArray(message.names)) {
      installed = new Set(message.names.map(n => String(n).toLowerCase()));
      document.querySelectorAll('.rf1vr-install').forEach(paint);
    }
    else if (message.type === 'list') { scan(); send(); }
    else if (message.type === 'point' && item) point(item.link);
  });
})();
