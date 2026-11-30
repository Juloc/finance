/* =====================================================================
 * The one icon file of the family (docs/RULES.md, KIT-01): simple icons on a 24 px grid, drawn with currentColor.
 * Most come from JulOS (own drawings; the older everyday ones follow the style of the Feather set, MIT, see THIRD-PARTY.md),
 * the rest were drawn for the base in the same style.
 * Shapes with an area carry class="f", filled dots class="d".
 *
 * Two packs (0.5.1, the owner's choice of 2026-11-30), drawn from the same shapes; an app picks ONE for the whole app and never mixes them on a page:
 *   outline   lines; the style "duo" tints the areas (the default)
 *   filled    the areas filled, the lines inside them cut out of the area
 * The pack is named once in the app's page: <html data-icons="filled">. Without it the pack is outline.
 *
 * Brand logos are a group of their own (BRANDS, brand() of base.js): only to link to that service, in its official shape, one colour.
 *
 * Use them through icon('name') of base.js, or <span data-icon="name"></span> in markup; never paste SVG into a page.
 * The catalogue (/base/catalog.html) shows them all, in both packs.
 * ===================================================================== */
const F = ' class="f"';
const D = ' class="d"';

export const GLYPHS = {
  // navigation and actions
  home: `<path${F} d="M3 10.5 12 3l9 7.5V20a1 1 0 0 1-1 1h-5v-6H9v6H4a1 1 0 0 1-1-1z"/>`,
  menu: '<path d="M4 7h16M4 12h16M4 17h16"/>',
  more: `<circle${D} cx="12" cy="5" r="1.4"/><circle${D} cx="12" cy="12" r="1.4"/><circle${D} cx="12" cy="19" r="1.4"/>`,
  search: '<circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/>',
  plus: '<path d="M12 5v14M5 12h14"/>',
  minus: '<path d="M5 12h14"/>',
  x: '<path d="M18 6 6 18M6 6l12 12"/>',
  check: '<path d="m5 12.5 4.5 4.5L19 7.5"/>',
  left: '<path d="m15 18-6-6 6-6"/>',
  right: '<path d="m9 18 6-6-6-6"/>',
  up: '<path d="m18 15-6-6-6 6"/>',
  down: '<path d="m6 9 6 6 6-6"/>',
  pause: '<path d="M9 5v14M15 5v14"/>',
  play: `<path${F} d="M7 4.5v15l12-7.5z"/>`,
  edit: '<path d="M12 20h9M16.5 3.5a2.1 2.1 0 0 1 3 3L7 19l-4 1 1-4z"/>',
  trash: '<path d="M4 7h16M10 11v6M14 11v6M6 7l1 12a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-12M9 7V5a1 1 0 0 1 1-1h4a1 1 0 0 1 1 1v2"/>',
  copy: `<rect${F} x="8" y="8" width="12" height="12" rx="2"/><path d="M16 8V6a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h2"/>`,
  download: '<path d="M12 3v12m0 0-4-4m4 4 4-4M5 21h14"/>',
  upload: '<path d="M12 15V4M7 9l5-5 5 5M5 15v3a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2v-3"/>',
  refresh: '<path d="M20 11a8 8 0 0 0-14.5-4.5L4 8M4 4v4h4M4 13a8 8 0 0 0 14.5 4.5L20 16M20 20v-4h-4"/>',
  external: '<path d="M14 4h6v6M20 4l-8.5 8.5M18 14v4a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4"/>',
  filter: `<path${F} d="M3 5h18l-7 8.5V20l-4-2v-4.5z"/>`,
  sliders: '<path d="M21 4h-7M10 4H3M21 12h-9M8 12H3M21 20h-5M12 20H3M14 2v4M8 10v4M16 18v4"/>',
  logout: '<path d="M9 4H6a2 2 0 0 0-2 2v12a2 2 0 0 0 2 2h3M15 8l4 4-4 4M19 12H9"/>',
  power: '<path d="M12 2v10M18.4 6.6a9 9 0 1 1-12.77.04"/>',
  // things
  list: `<path d="M9 6h11M9 12h11M9 18h11"/><circle${D} cx="4.5" cy="6" r="1.3"/><circle${D} cx="4.5" cy="12" r="1.3"/><circle${D} cx="4.5" cy="18" r="1.3"/>`,
  grid: `<path${F} d="M3 3h7v7H3zM14 3h7v7h-7zM14 14h7v7h-7zM3 14h7v7H3z"/>`,
  file: `<path${F} d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z"/><path d="M14 3v5h5M9 13h6M9 17h6"/>`,
  folder: `<path${F} d="M4 20h16a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.7-.9l-.8-1.2A2 2 0 0 0 7.9 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2z"/>`,
  bookmark: `<path${F} d="M6 3h12a1 1 0 0 1 1 1v17l-7-4.5L5 21V4a1 1 0 0 1 1-1z"/>`,
  inbox: `<path${F} d="M5.5 5h13L21 13v5a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-5z"/><path d="M3 13h5l1.5 3h5L16 13h5"/>`,
  star: `<path${F} d="m12 3 2.7 5.6 6.1.9-4.4 4.3 1 6.1L12 17l-5.4 2.9 1-6.1L3.2 9.5l6.1-.9z"/>`,
  bell: `<path${F} d="M6 16v-5a6 6 0 0 1 12 0v5l1.5 2h-15z"/><path d="M10 20.5a2 2 0 0 0 4 0"/>`,
  mail: `<rect${F} x="3" y="5" width="18" height="14" rx="2"/><path d="m3.5 7 8.5 6 8.5-6"/>`,
  clock: `<circle${F} cx="12" cy="12" r="10"/><path d="M12 6.5V12l3.5 2"/>`,
  globe: `<circle${F} cx="12" cy="12" r="10"/><path d="M2 12h20M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z"/>`,
  cloud: `<path${F} d="M17.5 19H9a7 7 0 1 1 6.7-9h1.8a4.5 4.5 0 1 1 0 9z"/>`,
  database: `<ellipse${F} cx="12" cy="5.5" rx="8" ry="3"/><path d="M4 5.5v13c0 1.7 3.6 3 8 3s8-1.3 8-3v-13M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3"/>`,
  bolt: `<path${F} d="M13 2 4.5 13.5H11L10 22l8.5-11.5H12z"/>`,
  activity: '<path d="M22 12h-4l-3 9L9 3l-3 9H2"/>',
  spark: `<path${F} d="M12 3l1.9 5.6L20 10l-6.1 1.4L12 17l-1.9-5.6L4 10l6.1-1.4zM19 15l.8 2.2L22 18l-2.2.8L19 21l-.8-2.2L16 18l2.2-.8z"/>`,
  // people, devices, safety
  user: `<circle${F} cx="12" cy="8" r="4"/><path${F} d="M4 21v-1a6 6 0 0 1 6-6h4a6 6 0 0 1 6 6v1"/>`,
  monitor: `<rect${F} x="2.5" y="3.5" width="19" height="13" rx="2"/><path d="M8 21h8M12 16.5V21"/>`,
  laptop: `<rect${F} x="5" y="5" width="14" height="10" rx="1.5"/><path d="M2.5 19h19"/>`,
  phone: `<rect${F} x="6.5" y="2.5" width="11" height="19" rx="2.5"/><path d="M11 18.5h2"/>`,
  lock: `<rect${F} x="4.5" y="10.5" width="15" height="10" rx="2"/><path d="M8 10.5V7.5a4 4 0 0 1 8 0v3"/>`,
  key: `<circle${F} cx="8" cy="15" r="4"/><path d="m10.8 12.2 8-8M16 7l3 3"/>`,
  shield: `<path${F} d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/>`,
  eye: `<path${F} d="M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12z"/><circle cx="12" cy="12" r="3"/>`,
  'eye-off': '<path d="M3 3l18 18M10.6 5.1A10.4 10.4 0 0 1 12 5c6.4 0 10 7 10 7a17.6 17.6 0 0 1-3 3.9M6.5 6.6A17.4 17.4 0 0 0 2 12s3.6 7 10 7a10 10 0 0 0 4.3-1M9.9 9.9a3 3 0 0 0 4.2 4.2"/>',
  // states
  info: `<circle${F} cx="12" cy="12" r="10"/><path d="M12 16v-4M12 8h.01"/>`,
  help: `<circle${F} cx="12" cy="12" r="10"/><path d="M9.5 9.5a2.5 2.5 0 1 1 3.6 2.2c-.7.4-1.1.9-1.1 1.8M12 17h.01"/>`,
  alert: `<path${F} d="M12 4 2.5 20h19z"/><path d="M12 10v4M12 17h.01"/>`,
  'check-circle': `<circle${F} cx="12" cy="12" r="10"/><path d="m8 12.5 3 3 5-6"/>`,
  'x-circle': `<circle${F} cx="12" cy="12" r="10"/><path d="m9 9 6 6M15 9l-6 6"/>`,
  circle: '<circle cx="12" cy="12" r="9"/>',
  // everyday and money (0.4.4, drawn for the categories of the finance app)
  cart: `<path${F} d="M5.6 7h14.9l-1.8 7.8a1.5 1.5 0 0 1-1.5 1.2H8.6a1.5 1.5 0 0 1-1.5-1.3z"/><path d="M2.5 3.5h2.2L5.6 7"/><circle${D} cx="9" cy="20" r="1.5"/><circle${D} cx="17" cy="20" r="1.5"/>`,
  fork: `<path${F} d="M17.5 13V3c-2 1.5-3 4-3 7.5V13z"/><path d="M6.5 3v5.5a2.5 2.5 0 0 0 5 0V3M9 3v18M17.5 13v8"/>`,
  coffee: `<path${F} d="M4 10h12v5a5 5 0 0 1-5 5H9a5 5 0 0 1-5-5z"/><path d="M16 11h1.5a2.5 2.5 0 0 1 0 5H16M8 3.5v3M12 3.5v3"/>`,
  flame: `<path${F} d="M12 22C15.9 22 19 18.9 19 15 19 11 16 9 15 3 12.5 4.5 11 7.5 11 10 10 9.5 9 8.5 8.6 7 6.5 9 5 11.8 5 15 5 18.9 8.1 22 12 22z"/><path d="M12 19a2.5 2.5 0 0 1-2.5-2.5c0-1.5 1.2-2.5 2.5-4 1.3 1.5 2.5 2.5 2.5 4A2.5 2.5 0 0 1 12 19z"/>`,
  drop: `<path${F} d="M12 3C9 7 5.5 10.8 5.5 14.5a6.5 6.5 0 0 0 13 0C18.5 10.8 15 7 12 3z"/><path d="M9 15a3 3 0 0 0 3 3"/>`,
  wifi: `<path d="M2 8.8a15 15 0 0 1 20 0M5 12.6a10 10 0 0 1 14 0M8.5 16.3a5 5 0 0 1 7 0"/><circle${D} cx="12" cy="19.8" r="1.4"/>`,
  car: `<path${F} d="M3 17v-4.5l2.2-5.6A2 2 0 0 1 7.1 5.5h9.8a2 2 0 0 1 1.9 1.4L21 12.5V17z"/><path d="M3 12.5h18M5.5 17v2.5M18.5 17v2.5"/><circle${D} cx="7" cy="14.8" r="1.1"/><circle${D} cx="17" cy="14.8" r="1.1"/>`,
  fuel: `<path${F} d="M4 21V5a2 2 0 0 1 2-2h6a2 2 0 0 1 2 2v16z"/><rect x="7" y="6" width="4" height="4" rx=".5"/><path d="M3 21h12M14 10h1.5a1.5 1.5 0 0 1 1.5 1.5v5a1.5 1.5 0 0 0 3 0V8.5l-3-3"/>`,
  plug: `<path${F} d="M6 7h12v4a6 6 0 0 1-12 0z"/><path d="M9 2.5V7M15 2.5V7M12 17v4.5"/>`,
  parking: `<rect${F} x="3" y="3" width="18" height="18" rx="4"/><path d="M9.5 17V7H13a3 3 0 0 1 0 6H9.5"/>`,
  bus: `<rect${F} x="4" y="3" width="16" height="15" rx="3"/><path d="M4 11h16M9.5 6h5M7 18v2.5M17 18v2.5"/><circle${D} cx="8" cy="14.5" r="1.1"/><circle${D} cx="16" cy="14.5" r="1.1"/>`,
  plane: `<path${F} d="M12 2.5c1 0 1.6 1 1.6 2.5v4.6l7.4 4.4v2l-7.4-2.2V18l2.4 1.8v1.7l-4-.9-4 .9v-1.7l2.4-1.8v-4.2L3 16v-2l7.4-4.4V5c0-1.5.6-2.5 1.6-2.5z"/>`,
  bag: `<path${F} d="M5 8h14l-1 12a1 1 0 0 1-1 1H7a1 1 0 0 1-1-1z"/><path d="M9 10.5v-4a3 3 0 0 1 6 0v4"/>`,
  shirt: `<path${F} d="M8.5 3 3 6l2 4.5 2.5-1V21h9V9.5l2.5 1L21 6l-5.5-3a3.5 3.5 0 0 1-7 0z"/>`,
  pill: `<path${F} d="M10.5 20.5a5 5 0 0 1-7-7l7-7a5 5 0 0 1 7 7z"/><path d="m7 10 7 7"/>`,
  heart: `<path${F} d="M12 20s-8-4.8-8-10.5a4.5 4.5 0 0 1 8-2.8 4.5 4.5 0 0 1 8 2.8C20 15.2 12 20 12 20z"/>`,
  paw: `<circle${F} cx="5.5" cy="10.5" r="1.8"/><circle${F} cx="9.3" cy="5.8" r="1.8"/><circle${F} cx="14.7" cy="5.8" r="1.8"/><circle${F} cx="18.5" cy="10.5" r="1.8"/><path${F} d="M12 12.5c-2.6 0-6 3.8-6 6.2 0 1.5 1.2 2.3 2.6 2.3 1.3 0 2.2-.8 3.4-.8s2.1.8 3.4.8c1.4 0 2.6-.8 2.6-2.3 0-2.4-3.4-6.2-6-6.2z"/>`,
  child: `<circle${F} cx="12" cy="13" r="8"/><path d="M12 5c-1.5 0-2-1.6-.5-2.5M9.5 16.5a3.5 3.5 0 0 0 5 0"/><circle${D} cx="9" cy="12.5" r="1.1"/><circle${D} cx="15" cy="12.5" r="1.1"/>`,
  school: `<path${F} d="M12 4 2 9l10 5 10-5z"/><path d="M6 11v5c0 1.5 2.7 3 6 3s6-1.5 6-3v-5M22 9v6"/>`,
  ticket: `<path${F} d="M3 7a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2v2.5a2.5 2.5 0 0 0 0 5V17a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-2.5a2.5 2.5 0 0 0 0-5z"/><path d="M14.5 5v2M14.5 11v2M14.5 17v2"/>`,
  bank: `<path${F} d="M3 9.5 12 4l9 5.5z"/><path d="M5.5 12.5v5M10 12.5v5M14 12.5v5M18.5 12.5v5M3 20.5h18"/>`,
  receipt: `<path${F} d="M5 3h14v18l-2.3-1.5-2.4 1.5-2.3-1.5L9.7 21l-2.4-1.5L5 21z"/><path d="M8.5 8h7M8.5 12h7M8.5 16h4"/>`,
  gift: `<rect${F} x="3.5" y="8" width="17" height="4" rx="1"/><path d="M5 12v8a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-8M12 8v13M12 8c-1-3-4.5-4.5-5.5-2.5S8.5 8 12 8zm0 0c1-3 4.5-4.5 5.5-2.5S15.5 8 12 8z"/>`,
  piggy: `<path${F} d="M5 12c0-3.5 3.5-6 7.5-6 1.6 0 3 .3 4.2.9L19.5 5v3.4c.8.8 1.3 1.6 1.6 2.6H22v4h-1.6a6 6 0 0 1-2.4 2.5V21h-3v-2h-4v2H8v-3.2C6.2 16.7 5 14.8 5 12z"/><path d="M5 11.5H4a1.5 1.5 0 0 1-1.5-1.5M10.5 9.5H14"/><circle${D} cx="17" cy="11" r="1"/>`,
  coins: `<ellipse${F} cx="7.5" cy="6.5" rx="4.5" ry="2.2"/><path d="M3 6.5v8c0 1.2 2 2.2 4.5 2.2M3 10.5c0 1.2 2 2.2 4.5 2.2s4.5-1 4.5-2.2v-4"/><circle${F} cx="17" cy="15.5" r="4.5"/><circle cx="17" cy="15.5" r="1.8"/>`,
  debt: `<path${F} d="M6.5 9h11L20 20.5H4z"/><path d="M9.5 9V7.5a2.5 2.5 0 0 1 5 0V9M9.5 15h5"/>`,
  briefcase: `<rect${F} x="3" y="7" width="18" height="13" rx="2"/><path d="M9 7V5a1 1 0 0 1 1-1h4a1 1 0 0 1 1 1v2M3 12.5h18"/>`,
  arrows: '<path d="M4 8h15m-4-4 4 4-4 4M20 16H5m4 4-4-4 4-4"/>',
  refund: `<circle${F} cx="12" cy="12" r="3.5"/><path d="M3 12a9 9 0 1 0 2.6-6.4L3 8M3 3v5h5"/>`,
  tag: `<path${F} d="M3 4v7.2a2 2 0 0 0 .6 1.4l8.8 8.8a2 2 0 0 0 2.8 0l6.2-6.2a2 2 0 0 0 0-2.8L12.6 3.6A2 2 0 0 0 11.2 3H4a1 1 0 0 0-1 1z"/><circle${D} cx="7.5" cy="7.5" r="1.5"/>`,
  wallet: `<rect${F} x="3" y="6" width="18" height="14" rx="2.5"/><path d="M5.5 6 15.5 3.3a1.5 1.5 0 0 1 1.9 1.4V6M21 11h-4a2 2 0 0 0 0 4h4"/><circle${D} cx="17" cy="13" r="1"/>`,
  card: `<rect${F} x="2.5" y="5" width="19" height="14" rx="2.5"/><path d="M2.5 10h19M6 15h4"/>`,
  safe: `<rect${F} x="3" y="3.5" width="18" height="16" rx="2"/><circle cx="13" cy="11.5" r="3.5"/><circle${D} cx="13" cy="11.5" r="1"/><path d="M6.5 9v5M6.5 19.5V21M17.5 19.5V21"/>`,
  chart: `<path d="M3 3v18h18"/><rect${F} x="6.5" y="12" width="2" height="6" rx="1"/><rect${F} x="11.5" y="7" width="2" height="11" rx="1"/><rect${F} x="16.5" y="10" width="2" height="8" rx="1"/>`,
  'house-loan': `<path${F} d="M3 10.5 12 3l9 7.5V20a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1z"/><path d="m9.5 17 5-5"/><circle${D} cx="9.6" cy="12.6" r="1.2"/><circle${D} cx="14.4" cy="16.4" r="1.2"/>`,
  // appearance
  sun: `<circle${F} cx="12" cy="12" r="4"/><path d="M12 2.5v2M12 19.5v2M2.5 12h2M19.5 12h2M5.3 5.3l1.4 1.4M17.3 17.3l1.4 1.4M5.3 18.7l1.4-1.4M17.3 6.7l1.4-1.4"/>`,
  moon: `<path${F} d="M20 14.5A8 8 0 0 1 9.5 4a8 8 0 1 0 10.5 10.5z"/>`,
};

/* ---------- brand logos (0.5.1, KIT-01) ----------
 * Only to link to the service they name (a profile, a chat, a repository), never as decoration or for something else. Each in its official shape,
 * filled with currentColor (one colour, which the guidelines of each brand allow). A space stands between numbers that were
 * written together ("3.074 .149"), the same path, so no run of numbers reads like an address. The paths come from Simple Icons 16.39.0 (CC0 1.0,
 * simpleicons.org); the marks themselves are trademarks of their owners:
 *   whatsapp   WhatsApp, Meta Platforms        instagram  Instagram, Meta Platforms        github  GitHub, GitHub Inc.
 * A new brand: its path from Simple Icons, its owner in this list, and a line in THIRD-PARTY.md. */
export const BRANDS = {
  whatsapp: '<path d="M17.472 14.382c-.297-.149-1.758-.867-2.03-.967-.273-.099-.471-.148-.67 .15-.197 .297-.767 .966-.94 1.164-.173 .199-.347 .223-.644 .075-.297-.15-1.255-.463-2.39-1.475-.883-.788-1.48-1.761-1.653-2.059-.173-.297-.018-.458 .13-.606 .134-.133 .298-.347 .446-.52 .149-.174 .198-.298 .298-.497 .099-.198 .05-.371-.025-.52-.075-.149-.669-1.612-.916-2.207-.242-.579-.487-.5-.669-.51-.173-.008-.371-.01-.57-.01-.198 0-.52 .074-.792 .372-.272 .297-1.04 1.016-1.04 2.479 0 1.462 1.065 2.875 1.213 3.074 .149 .198 2.096 3.2 5.077 4.487 .709 .306 1.262 .489 1.694 .625 .712 .227 1.36 .195 1.871 .118 .571-.085 1.758-.719 2.006-1.413 .248-.694 .248-1.289 .173-1.413-.074-.124-.272-.198-.57-.347m-5.421 7.403h-.004a9.87 9.87 0 01-5.031-1.378l-.361-.214-3.741 .982 .998-3.648-.235-.374a9.86 9.86 0 01-1.51-5.26c.001-5.45 4.436-9.884 9.888-9.884 2.64 0 5.122 1.03 6.988 2.898a9.825 9.825 0 012.893 6.994c-.003 5.45-4.437 9.884-9.885 9.884m8.413-18.297A11.815 11.815 0 0012.05 0C5.495 0 .16 5.335 .157 11.892c0 2.096 .547 4.142 1.588 5.945L.057 24l6.305-1.654a11.882 11.882 0 005.683 1.448h.005c6.554 0 11.89-5.335 11.893-11.893a11.821 11.821 0 00-3.48-8.413Z"/>',
  instagram: '<path d="M7.0301 .084c-1.2768 .0602-2.1487 .264-2.911 .5634-.7888 .3075-1.4575 .72-2.1228 1.3877-.6652 .6677-1.075 1.3368-1.3802 2.127-.2954 .7638-.4956 1.6365-.552 2.914-.0564 1.2775-.0689 1.6882-.0626 4.947 .0062 3.2586 .0206 3.6671 .0825 4.9473 .061 1.2765 .264 2.1482 .5635 2.9107 .308 .7889 .72 1.4573 1.388 2.1228 .6679 .6655 1.3365 1.0743 2.1285 1.38 .7632 .295 1.6361 .4961 2.9134 .552 1.2773 .056 1.6884 .069 4.9462 .0627 3.2578-.0062 3.668-.0207 4.9478-.0814 1.28-.0607 2.147-.2652 2.9098-.5633 .7889-.3086 1.4578-.72 2.1228-1.3881 .665-.6682 1.0745-1.3378 1.3795-2.1284 .2957-.7632 .4966-1.636 .552-2.9124 .056-1.2809 .0692-1.6898 .063-4.948-.0063-3.2583-.021-3.6668-.0817-4.9465-.0607-1.2797-.264-2.1487-.5633-2.9117-.3084-.7889-.72-1.4568-1.3876-2.1228C21.2982 1.33 20.628 .9208 19.8378 .6165 19.074 .321 18.2017 .1197 16.9244 .0645 15.6471 .0093 15.236-.005 11.977 .0014 8.718 .0076 8.31 .0215 7.0301 .0839m.1402 21.6932c-1.17-.0509-1.8053-.2453-2.2287-.408-.5606-.216-.96-.4771-1.3819-.895-.422-.4178-.6811-.8186-.9-1.378-.1644-.4234-.3624-1.058-.4171-2.228-.0595-1.2645-.072-1.6442-.079-4.848-.007-3.2037 .0053-3.583 .0607-4.848 .05-1.169 .2456-1.805 .408-2.2282 .216-.5613 .4762-.96 .895-1.3816 .4188-.4217 .8184-.6814 1.3783-.9003 .423-.1651 1.0575-.3614 2.227-.4171 1.2655-.06 1.6447-.072 4.848-.079 3.2033-.007 3.5835 .005 4.8495 .0608 1.169 .0508 1.8053 .2445 2.228 .408 .5608 .216 .96 .4754 1.3816 .895 .4217 .4194 .6816 .8176 .9005 1.3787 .1653 .4217 .3617 1.056 .4169 2.2263 .0602 1.2655 .0739 1.645 .0796 4.848 .0058 3.203-.0055 3.5834-.061 4.848-.051 1.17-.245 1.8055-.408 2.2294-.216 .5604-.4763 .96-.8954 1.3814-.419 .4215-.8181 .6811-1.3783 .9-.4224 .1649-1.0577 .3617-2.2262 .4174-1.2656 .0595-1.6448 .072-4.8493 .079-3.2045 .007-3.5825-.006-4.848-.0608M16.953 5.5864A1.44 1.44 0 1 0 18.39 4.144a1.44 1.44 0 0 0-1.437 1.4424M5.8385 12.012c.0067 3.4032 2.7706 6.1557 6.173 6.1493 3.4026-.0065 6.157-2.7701 6.1506-6.1733-.0065-3.4032-2.771-6.1565-6.174-6.1498-3.403 .0067-6.156 2.771-6.1496 6.1738M8 12.0077a4 4 0 1 1 4.008 3.9921A3.9996 3.9996 0 0 1 8 12.0077"/>',
  github: '<path d="M12 .297c-6.63 0-12 5.373-12 12 0 5.303 3.438 9.8 8.205 11.385 .6 .113 .82-.258 .82-.577 0-.285-.01-1.04-.015-2.04-3.338 .724-4.042-1.61-4.042-1.61C4.422 18.07 3.633 17.7 3.633 17.7c-1.087-.744 .084-.729 .084-.729 1.205 .084 1.838 1.236 1.838 1.236 1.07 1.835 2.809 1.305 3.495 .998 .108-.776 .417-1.305 .76-1.605-2.665-.3-5.466-1.332-5.466-5.93 0-1.31 .465-2.38 1.235-3.22-.135-.303-.54-1.523 .105-3.176 0 0 1.005-.322 3.3 1.23 .96-.267 1.98-.399 3-.405 1.02 .006 2.04 .138 3 .405 2.28-1.552 3.285-1.23 3.285-1.23 .645 1.653 .24 2.873 .12 3.176 .765 .84 1.23 1.91 1.23 3.22 0 4.61-2.805 5.625-5.475 5.92 .42 .36 .81 1.096 .81 2.22 0 1.606-.015 2.896-.015 3.286 0 .315 .21 .69 .825 .57C20.565 22.092 24 17.592 24 12.297c0-6.627-5.373-12-12-12"/>',
};

/* ---------- the packs ---------- */
export const PACKS = ['outline', 'filled'];
let pack = null;
/** The pack of this page: <html data-icons="filled">, read once (one pack per app, never mixed on a page). */
export function iconPack() {
  if (pack === null) pack = typeof document !== 'undefined' && PACKS.includes(document.documentElement.dataset.icons) ? document.documentElement.dataset.icons : 'outline';
  return pack;
}

let cut = 0;
const PART = /<(?:path|circle|rect|ellipse)\b[^>]*\/>/g;
const plain = (part) => part.replace(/ class="[fd]"/, '');
/**
 * The filled form of an icon: its areas filled, and every line or dot that lies inside an area cut out of it (a mask, clipped to the areas),
 * so the details of a file, a mail or a tag stay visible. An icon without areas stays as it is.
 */
function filledMarkup(markup) {
  const parts = markup.match(PART) || [];
  const areas = parts.filter((x) => x.includes(' class="f"'));
  if (!areas.length) return markup;
  const lines = parts.filter((x) => !/ class="[fd]"/.test(x)), dots = parts.filter((x) => x.includes(' class="d"'));
  const id = 'icut' + ++cut;
  return `<defs><clipPath id="${id}c">${areas.map(plain).join('')}</clipPath>`
    + `<mask id="${id}m" maskUnits="userSpaceOnUse" x="-2" y="-2" width="28" height="28"><rect x="-2" y="-2" width="28" height="28" fill="white" stroke="none"/>`
    + `<g clip-path="url(#${id}c)" fill="none" stroke="black">${lines.join('')}${dots.map((d) => plain(d).replace('/>', ' fill="black" stroke="none"/>')).join('')}</g></mask></defs>`
    + `<g mask="url(#${id}m)">${areas.join('')}${lines.join('')}${dots.join('')}</g>`;
}

/**
 * The SVG markup of an icon (empty drawing when there is no such icon). cls: extra classes, for example "l" or "duo".
 * packName: only for the catalogue, which shows both packs; an app never passes it (its page names the pack).
 */
export function glyph(name, cls = '', packName = iconPack()) {
  const filled = packName === 'filled';
  const classes = 'icon' + (filled ? ' filled' : '') + (cls ? ' ' + cls : '');
  return `<svg class="${classes}" viewBox="0 0 24 24" aria-hidden="true" focusable="false">${filled ? filledMarkup(GLYPHS[name] || '') : GLYPHS[name] || ''}</svg>`;
}

/** The SVG markup of a brand logo (BRANDS). */
export const brandGlyph = (name, cls = '') => `<svg class="icon brand${cls ? ' ' + cls : ''}" viewBox="0 0 24 24" aria-hidden="true" focusable="false">${BRANDS[name] || ''}</svg>`;
