# Finanzen

**Finanzen shows all your money in one place: your accounts and every booking, straight from your banks, on your phone and on your desktop.**
It runs on your own server, so your bank data stays with you.

![Finanzen on a computer: the start page with the money available, the month so far and the next days](docs/screenshots/start-wide-light.png)

## What it does

- **All your money on one page.** The start page shows what is available, how the month goes, what comes in the next days and the latest bookings.
- **Bookings arrive by themselves.** Connect your bank once, also banks that only speak the older German online banking, or import the files of your bank or finance app (CSV, CAMT, MT940, the Finanzguru export). A booking you already have is never added twice.
- **Order without work.** Categories, merchants and transfers are recognised by rules that learn from what you choose.
- **Plan ahead.** Contracts with their price changes and notice dates, budgets, a forecast of your balance and savings goals that tell you what to put aside each month.
- **See where it goes.** Spending per month, category and merchant, your net worth with assets, loans and depots, and a tax year that collects what could matter for your tax return.
- **Share an account.** Give a person on your server the right to read or to write one account, and take it back at any time.
- **Only for you.** Your data stays on your own server. Signing in needs your password and a code from your phone, and the tools for an AI assistant are off until you turn them on.

| Bookings on a phone | Contracts on a phone | Net worth on a phone |
|---|---|---|
| ![The timeline of bookings on a phone](docs/screenshots/bookings-phone-light.png) | ![Contracts with a proposal on a phone](docs/screenshots/planning-phone-light.png) | ![Net worth over time on a phone](docs/screenshots/wealth-phone-light.png) |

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
