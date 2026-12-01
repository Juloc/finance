#!/usr/bin/env python3
"""Development only: reads the pages of Konten and Buchungen the way a person reads them, for the smoke scripts (nothing here is an address the server added for scripts).
   pages.py accounts   < /accounts               one line per account: id, name, the balances (the first is the headline) as plain numbers with their currency sign
   pages.py rows       < /bookings?...            one line per booking row: id, day, amount
   pages.py has TEXT   < any page                 exit 0 when the visible text holds TEXT
   pages.py columns    < /settings/import/ID      the column step of a CSV: one line name=value for each choice that is selected (role.0=booking_day, ...)
   pages.py plan       < /settings/data/restore?job=ID  the numbers of the dry run's strip: new, same, differs, refused (all kinds together)
   pages.py runs       < /settings/import/ID?step=dry   one line per account of the dry run: the run's id and its digest (the hidden fields of the apply form)
The pages are asked in English (Accept-Language: en), so numbers are 1,234.56 and the plain text is the English texts."""
import html, re, sys

def number(text):
    m = re.search(r"([+-]?)\s*([0-9][0-9,]*\.?[0-9]*)", text.replace("−", "-"))
    return (m.group(1) + m.group(2).replace(",", "")) if m else ""

def accounts(page):
    for row in re.findall(r'<li class="acc-row[^"]*">(.*?)</li>', page, re.S):
        ident = re.search(r'href="/accounts/([0-9a-f-]{36})(?:#today)?"', row)
        name = re.search(r'<span class="acc-name">(.*?)</span>', row, re.S)
        bal = re.search(r'<span class="acc-balance">(.*?)</span>\s*</a>', row, re.S)
        values = [number(html.unescape(re.sub(r"<[^>]+>", "", s))) for s in re.findall(r'<span class="money[^"]*">(.*?)</span>', bal.group(1), re.S)] if bal else []
        print(ident.group(1) if ident else "", html.unescape(name.group(1)) if name else "", *values, sep="\t")

def rows(page):
    for day in re.findall(r'<section class="day[^"]*"[^>]*data-day="([0-9-]+)"[^>]*>(.*?)</section>', page, re.S):
        for item in re.findall(r'<li class="day-item[^"]*">(.*?)</li>', day[1], re.S):
            ident = re.search(r'href="/bookings/([0-9a-f-]{36})"', item)
            amount = re.search(r'<span class="day-amount">.*?<span class="money[^"]*">(.*?)</span>\s*</span>', item, re.S)
            print(ident.group(1) if ident else "", day[0], number(html.unescape(re.sub(r"<[^>]+>", "", amount.group(1)))) if amount else "", sep="\t")

def columns(page):
    for name, body in re.findall(r'<select[^>]*name="(role\.\d+)"[^>]*>(.*?)</select>', page, re.S):
        chosen = re.search(r'<option value="([a-z_]+)"\s+selected', body)
        print(name, chosen.group(1) if chosen else "ignore", sep="=")

def runs(page):
    for i in range(100):
        run = re.search(r'name="run\.%d" value="([0-9a-f-]{36})"' % i, page)
        digest = re.search(r'name="digest\.%d" value="([0-9a-f]{64})"' % i, page)
        if not run or not digest: break
        print(run.group(1), digest.group(1), sep="\t")

def plan(page):
    print(*re.findall(r'number-value">([0-9]+)', page)[:4], sep="\t")

page = sys.stdin.read()
cmd = sys.argv[1]
if cmd == "accounts": accounts(page)
elif cmd == "rows": rows(page)
elif cmd == "columns": columns(page)
elif cmd == "runs": runs(page)
elif cmd == "plan": plan(page)
elif cmd == "has": sys.exit(0 if sys.argv[2] in html.unescape(re.sub(r"<[^>]+>", " ", page)) else 1)
else: sys.exit(2)
