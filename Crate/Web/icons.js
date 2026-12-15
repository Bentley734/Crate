'use strict';
const paths = {
  track:'<path d="M9 17V5l12-2v12M9 9l12-2"/><ellipse cx="5.8" cy="17.5" rx="3.2" ry="2.7"/><ellipse cx="17.8" cy="15.5" rx="3.2" ry="2.7"/>',
  album:'<circle cx="12" cy="12" r="9.5"/><circle cx="12" cy="12" r="2.5"/><path d="M6.3 11a5.9 5.9 0 0 1 4.6-4.8m6.8 6.8a5.9 5.9 0 0 1-4.6 4.8"/>',
  artist:'<circle cx="10" cy="7.5" r="4"/><path d="M2.5 20v-1A5 5 0 0 1 7.5 14h5a5 5 0 0 1 5 5v1M16 4a4 4 0 0 1 0 7m2 3a5 5 0 0 1 3.5 5v1"/>',
  playlist:'<path d="M3 5h13M3 10h10M3 15h6m9 2V9l4-1"/><ellipse cx="15" cy="17.5" rx="3.2" ry="2.7"/>',
  folder:'<path d="M2 7V5a2 2 0 0 1 2-2h5l3 3h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2zM2 10h20"/>',
  download:'<path d="M12 3v12m-5-5 5 5 5-5M4 15v3a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-3"/>',
  downloads:'<circle cx="12" cy="12" r="9.5"/><path d="M12 7v10m-4-4 4 4 4-4"/>',
  update:'<path d="M21 12a9 9 0 1 1-2.4-6.1L21 8.5M21 3v5.5h-5.5M12 16V8m-3 3 3-3 3 3"/>',
  search:'<circle cx="10.6" cy="10.6" r="7"/><path d="m16 16 5 5"/>',
  grid:'<rect x="3" y="3" width="7" height="7" rx="1.2"/><rect x="14" y="3" width="7" height="7" rx="1.2"/><rect x="3" y="14" width="7" height="7" rx="1.2"/><rect x="14" y="14" width="7" height="7" rx="1.2"/>',
  list:'<path d="M3 5h1m4 0h13M3 12h1m4 0h13M3 19h1m4 0h13"/>',
  sort:'<path d="M3 6h12M3 11h9m-9 5h5m10-7v11l-3-3m3 3 3-3"/>',
  server:'<rect x="3" y="3" width="18" height="8" rx="2"/><rect x="3" y="13" width="18" height="8" rx="2"/><path d="M7 7h.1M7 17h.1"/>',
  gear:'<path d="m9.5 2-.6 2.4-2 .9-2.3-1.1-2.4 4.2 2 1.6v4l-2 1.6 2.4 4.2 2.3-1.1 2 .9.6 2.4h5l.6-2.4 2-.9 2.3 1.1 2.4-4.2-2-1.6v-4l2-1.6-2.4-4.2-2.3 1.1-2-.9-.6-2.4z"/><circle cx="12" cy="12" r="3.5"/>',
  file:'<path d="M6 2h8l5 5v13a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2ZM14 2v6h5"/>',
  pc:'<rect x="2" y="3" width="20" height="14" rx="2"/><path d="M12 17v4m-5 0h10"/>',
  exit:'<path d="M10 4H4v16h6m-1-8h12m-5-5 5 5-5 5"/>',
  check:'<path d="m5 12 5 5 9-10"/>',
  refresh:'<path d="M20 4v6h-6M4 20v-6h6m10-4A8.2 8.2 0 0 0 5 7m-1 7a8.2 8.2 0 0 0 15 3"/>',
  left:'<path d="m14.5 5-7 7 7 7"/>',right:'<path d="m9.5 5 7 7-7 7"/>',down:'<path d="m5 9 7 7 7-7"/>',
  arrow:'<path d="M3 12h17m-7-7 7 7-7 7"/>',close:'<path d="M6 6l12 12M6 18 18 6"/>',
  open:'<path d="M14 4h6v6m0-6L10 14m-1-9H5a2 2 0 0 0-2 2v12a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-4"/>',
  clock:'<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>',
  info:'<circle cx="12" cy="12" r="9.5"/><path d="M12 11v5m0-9v.1"/>',
  plex:'<path fill="currentColor" stroke="none" d="M5 2h7l7 10-7 10H5l7-10z"/>'
};
function icon(name, size = 19) {
  return '<svg aria-hidden="true" width="'+size+'" height="'+size+'" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round">'+paths[name]+'</svg>';
}
