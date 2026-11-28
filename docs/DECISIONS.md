# Decisions

A SHOULD rule of the base that this app does not follow is written here with its reason (CLAUDE.md, rule 1). A MUST rule that does not fit is not broken here: it is changed in the base first.

## Merchant logos and pictures are data, not symbols (KIT-01, SEC-02)

KIT-01 ("no brand logos") is about the app's own symbols. A merchant's logo or a picture the person chose for a merchant is the person's content, like a profile picture (agreed with the base's chief chat on 2026-11-28; the base adds this sentence to KIT-01). Conditions:

- **Fetched only on an action of the person** ("Logo holen" in the merchant's dialog), never while a page is shown.
- **Kept and served by the app itself,** never as a link to the other site (SEC-02: no foreign origin in a page).
- **Fixed limits on the fetch:**
  - https only, no private or local addresses;
  - every redirect is checked against the same rules;
  - size and type are limited;
  - a raster image is decoded and encoded again, and an SVG is refused.

  The fetch follows FullWorth's `BrandLogoFetcher`, except that FullWorth kept only SVG.
- An uploaded photo follows the same limits (type, size, decoded and encoded again).
- **Open (CODE-02):** .NET has no image codec of its own on Linux, so "decoded and encoded again" needs a package or the base's help. Until that is settled: PNG, JPEG and WebP only, checked by their header and dimensions, at most 256 KB, served with their exact type, `nosniff` and `img-src 'self'`. Raised with the base's chief chat.

