# Finanzen

**Finanzen shows all your money in one place: your accounts and every booking, straight from your banks, on your phone and on your desktop.**
It runs on your own server, so your bank data stays with you.

Finanzen is in development and not released yet.

## What it does

- **All accounts on one page.** Your accounts side by side, each with its balance.
- **Every booking in one timeline.** One endless list, day by day, that you can filter by account and search.
- **Bookings arrive by themselves.** Connect your bank once, and new bookings come in on their own, also from banks that only speak the older German online banking.
- **Bring your history along.** Import the files your bank or your finance app gives you (CSV, CAMT and MT940, the Finanzguru export); a booking you already have is never added twice.
- **Numbers you can trust.** Every amount is kept exactly as the bank sent it, never rounded or guessed, and every total can be traced back to its bookings.
- **Only for you.** Signing in needs your password and a code from your phone, and connecting a bank asks you to confirm it is you.

## Install

You need Docker with Compose. In the folder of this repository:

```bash
docker compose up -d --build
```

```bash
docker compose logs app
```

Open `http://localhost:8080`. At the first start the setup asks for the setup code from the log, then creates the first account
(password, authenticator app, recovery codes). There is nothing to configure in files: the settings live in the app.

For anything but this machine, put a reverse proxy with HTTPS in front and set its address in the app (Settings, Installation, trusted proxies).

**Update:** get the new version of the repository and run `docker compose up -d --build` again; the database is brought up to date at the start.

**Backup:** everything worth keeping is in two volumes, `db` (the database) and `data` (the server's key file). Back up both.

## More

- Working on Finanzen: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)
- What the app is meant to become: [docs/SCOPE.md](docs/SCOPE.md)
- How it is built: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
- What changed in each version: [CHANGELOG.md](CHANGELOG.md)
- The rules of the app family: [base/RULES.md](base/RULES.md)

## Licence

MIT, see [LICENSE](LICENSE).
