<p align="center"><img src="docs/pictures/head.webp" alt="Finance: all your money on one page, on your own server"></p>

<p align="center">
  <a href="https://github.com/Juloc/finance/releases"><img src="https://img.shields.io/github/v/release/Juloc/finance?include_prereleases&display_name=release&label=release&color=1f1f1f" alt="Newest release"></a>
  <img src="https://img.shields.io/badge/.NET-10-512bd4?logo=dotnet&logoColor=white" alt=".NET 10">
  <img src="https://img.shields.io/badge/PostgreSQL-18-4169e1?logo=postgresql&logoColor=white" alt="PostgreSQL 18">
  <img src="https://img.shields.io/badge/Docker-ready-2496ed?logo=docker&logoColor=white" alt="Runs in Docker">
  <a href="https://github.com/Juloc/JulOS"><img src="https://img.shields.io/badge/part_of-JulOS-8b6fe0" alt="Part of JulOS"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/licence-MIT-2ea44f" alt="MIT licence"></a>
</p>

<p align="center">
  <a href="#install-it">Install</a> ·
  <a href="https://github.com/Juloc/finance/releases">What is new</a> ·
  <a href="https://github.com/Juloc/JulOS">JulOS</a> ·
  <a href="https://github.com/Juloc/finance/issues">Something is wrong?</a>
</p>

## What is left this month?

The start page tells you, with everything that is still to come.

![The start page with what is free until the end of the month](docs/pictures/start.webp)

## Your bookings come in by themselves

Connect your bank once. Groceries, rent and the streaming you forgot about sort themselves.

![Bookings with their categories](docs/pictures/bookings.webp)

## Contracts that cannot hide

You see what gets more expensive, and until when you can cancel.

![Contracts with their next payments and the fixed costs](docs/pictures/contracts.webp)

## Watch it grow

Accounts, savings, shares and loans in one line over the years.

<img src="docs/pictures/wealth-phone.webp" width="49%" alt="Net worth on a phone"> <img src="docs/pictures/wealth-phone-dark.webp" width="49%" alt="Net worth on a phone in the dark">

## At home in JulOS

<a href="https://github.com/Juloc/JulOS"><img src="docs/pictures/julos.webp" alt="Part of JulOS: your own desk in the browser, one sign-in for all your apps"></a>

Finance opens in a window on your JulOS desk, next to your mail, your files and everything else. You sign in once. It also runs fine on its own.

## Install it

Open the store in [JulOS](https://github.com/Juloc/JulOS), choose Finance and press Install.

Without JulOS, all you need is Docker and one file:

```bash
curl -O https://raw.githubusercontent.com/Juloc/finance/main/docker-compose.yml
docker compose up -d
docker compose logs app
```

Open `http://localhost:8080` and type in the setup code from the last command.

To update, run `docker compose pull` and then `docker compose up -d` again.

A reverse proxy and backups: [docs/INSTALL.md](docs/INSTALL.md).

## Parts from elsewhere

- The names of German shop chains come from the [Name Suggestion Index](https://github.com/osmlab/name-suggestion-index) of OpenStreetMap, BSD-3-Clause ([licence](src/Finance/Categories/Data/chains.LICENSE.txt)).
