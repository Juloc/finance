# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- Added: the image is published as `ghcr.io/juloc/finance` on every version tag (dev tags too), and `store/install.json` lets the docker app's store install the app.
- Bank connections (milestone 2, B2): the person's own Enable Banking application, the client, the connect flow with its callback page and the choice of accounts.
- The background runner with its job table, the first job (expiring import plans) and the settings of the bank connections (milestone 2, B1).
- Pages of milestone 1 (Konten, Buchungen, Import, Einstellungen), the balance at the end of a day, booking filters.

## 0.1.0

- Made from base 0.4.0 with `new-app.sh`.
