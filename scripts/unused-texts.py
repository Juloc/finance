#!/usr/bin/env python3
"""Lists the text keys of the app that no code can reach (and exits 1 when there is one). Run from anywhere: scripts/unused-texts.py

A key is reachable when the code of the app or of the base names it, when it is the plural form of a named key, when it is a named key plus
one of SUFFIXES, when it starts with one of PREFIXES (put together at run time), when it is the text of an error code the code names
(err.<code>), the title or text of a write tool (aitool.<tool>.*), or a key the base has itself (the app only says it in its own words).
A new key that is put together at run time gets its prefix or suffix here.
"""
import os
import re
import sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
TEXTS = os.path.join(ROOT, "src", "Finance", "Texts")

PREFIXES = """
analysis.as. analysis.own.like. analysis.period. analysis.than. asset.fact. asset.kind. asset.method. asset.usage. asset.value. bank.flag. banks.env.
banks.provider. banks.run.trigger. booking.month. booking.strength. booking.sure. booking.why. budget.carry_start. budget.group. budget.period. budget.scope.
collection.pending. collection.state. contract.rhythm. contract.state. contracts.group. contracts.period. contracts.span. contracts.unit_one.
counting. country. currency. cycle. data.kind. data.outcome. depot.import.reason. depot.reason. depot.window. export.not. export.reason. filter.
flow.k. forecast.assume. forecast.count. forecast.item. forecast.kind. forecast.signs. forecast.tip. form.error. free.k. guide.s. hint.bank.
hint.budget. import.by. import.next. import.reason. import.review.by. import.role. index.fund. index.reason. job.step. kind. loan.began_computed.
loan.cycle. loan.kind. merchants.bookings. notice. notices.before. notices.k. notices.sort. notices.why. origin.effect. origin.kind. place.part.
rule.dir. rule.field. rule.mode. same.from_ same.own_ share.mode. start.own. start.set. start.size_ start.step_ start.w. start.wd. tax.capital.type.
tax.check. tax.code. tax.reason. tax.receipt. tax.status. tidyai.data_ tips.amount. total. trade.type. transfer.made. transfer.weekday. wealth.group.
wealth.in. wealth.n. wealth.range. worth.
""".split()

# a number is added: a month's name, a span of the forecast
NUMBERED = re.compile(r"(analysis\.mon(th)?|forecast\.[hs])\d+$")

# endings that are added to a named key
SUFFIXES = [".why", ".n", ".none", ".short", "_sub", "_text", "_one", "_n", "_salary", "_own", "_early", "_short"]
PLURALS = (".zero", ".one", ".two", ".few", ".many", ".other")


def walk(folder, endings):
    for path, folders, files in os.walk(folder):
        folders[:] = [f for f in folders if f not in ("bin", "obj", "Texts", "node_modules")]
        for name in files:
            if name.endswith(endings):
                with open(os.path.join(path, name), encoding="utf-8-sig") as f:
                    yield f.read()


def keys_of(path):
    with open(path, encoding="utf-8-sig") as f:
        return [line.split("=", 1)[0].strip() for line in f if "=" in line and not line.startswith("#")]


def snake(name):
    return re.sub(r"(?<=[a-z0-9])(?=[A-Z])", "_", name).lower()


def main():
    code = list(walk(os.path.join(ROOT, "src"), (".cs", ".js", ".css"))) + list(walk(os.path.join(ROOT, "base", "src"), (".cs", ".js")))
    named = set()
    for text in code:
        named.update(re.findall(r"[a-z][a-z0-9_]*(?:\.[a-z0-9_]+)*", text))
    tools = {snake(m) for text in code for m in re.findall(r"\bclass\s+([A-Z]\w+)", text)}

    base_keys = set()
    for path, _, files in os.walk(os.path.join(ROOT, "base", "src")):
        if os.path.basename(path) == "Texts":
            for name in files:
                if name in ("de.txt", "en.txt"):
                    base_keys.update(keys_of(os.path.join(path, name)))

    def reachable(key):
        stems = [key] + [key[: -len(p)] for p in PLURALS if key.endswith(p)]
        stems += [s[: -len(x)] for s in list(stems) for x in SUFFIXES if s.endswith(x)]
        if key in base_keys or key.startswith(tuple(PREFIXES)) or NUMBERED.match(key):
            return True
        if any(s in named for s in stems):
            return True
        if key.startswith("err.") and any(s[4:] in named for s in stems):
            return True
        parts = key.split(".")
        return parts[0] == "aitool" and len(parts) == 3 and parts[1] in tools

    unused = []
    keys = {lang: keys_of(os.path.join(TEXTS, lang + ".txt")) for lang in ("de", "en")}
    for lang, list_ in keys.items():
        unused += [f"{lang}.txt: {k}" for k in list_ if not reachable(k)]
    if "--list" in sys.argv:
        print("\n".join(unused))
    if unused:
        print(f"{len(unused)} text keys no code can reach" + ("" if "--list" in sys.argv else " (--list names them)"))
        return 1
    print(f"{len(keys['en'])} keys, every one reachable")
    return 0


if __name__ == "__main__":
    sys.exit(main())
