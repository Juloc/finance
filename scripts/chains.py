#!/usr/bin/env python3
"""Makes src/Finance/Categories/Data/chains.tsv, the shop chains of Germany, from the Name Suggestion Index of OpenStreetMap (BSD-3-Clause,
see Data/chains.LICENSE.txt). Only the names, their other spellings and the category key are taken. Run with a downloaded nsi.json:

    python3 -I scripts/chains.py path/to/nsi.json

Nothing is fetched when the app runs; the file is checked in. One line: "name|other spelling|...<TAB>category key<TAB>w", where "w" (weak) means the
name counts only when the whole counterparty is the name (apart from numbers, town and legal form).
"""
import json
import os
import re
import sys
import unicodedata

OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src", "Finance", "Categories", "Data", "chains.tsv")

# which OpenStreetMap tag is which category of the app; a tag that is not here (banks, cash machines, car dealers, charging, offices ...) is left out
TAGS = {
    "shop/bakery": "food.bakery", "shop/pastry": "food.bakery",
    "amenity/cafe": "food.restaurants", "amenity/fast_food": "food.restaurants", "amenity/restaurant": "food.restaurants", "amenity/ice_cream": "food.restaurants",
    "amenity/pub": "food.restaurants", "amenity/bar": "food.restaurants",
    "shop/supermarket": "food.groceries", "shop/convenience": "food.groceries", "shop/beverages": "food.groceries", "shop/butcher": "food.groceries", "shop/deli": "food.groceries",
    "shop/health_food": "food.groceries", "shop/wine": "food.groceries", "shop/tea": "food.groceries", "shop/coffee": "food.groceries", "shop/confectionery": "food.groceries",
    "shop/chocolate": "food.groceries", "shop/wholesale": "food.groceries",
    "shop/chemist": "shopping.drugstore",
    "shop/cosmetics": "shopping.beauty", "shop/perfumery": "shopping.beauty", "shop/beauty": "shopping.beauty", "shop/hairdresser": "shopping.beauty", "shop/hairdresser_supply": "shopping.beauty",
    "shop/clothes": "shopping.clothing", "shop/shoes": "shopping.clothing",
    "shop/bag": "shopping", "shop/leather": "shopping", "shop/fashion_accessories": "shopping", "shop/jewelry": "shopping", "shop/watches": "shopping", "shop/fabric": "shopping",
    "shop/department_store": "shopping", "shop/variety_store": "shopping", "shop/gift": "shopping", "shop/houseware": "shopping", "shop/toys": "shopping", "shop/stationery": "shopping",
    "shop/newsagent": "shopping", "shop/kiosk": "shopping", "shop/photo": "shopping", "shop/tobacco": "shopping", "shop/florist": "shopping", "shop/candles": "shopping",
    "shop/furniture": "shopping.furniture", "shop/bed": "shopping.furniture", "shop/kitchen": "shopping.furniture", "shop/interior_decoration": "shopping.furniture", "shop/household_linen": "shopping.furniture",
    "shop/doityourself": "shopping.hardware", "shop/hardware": "shopping.hardware", "shop/paint": "shopping.hardware", "shop/garden_centre": "shopping.hardware",
    "shop/electronics": "shopping.electronics", "shop/computer": "shopping.electronics", "shop/hifi": "shopping.electronics", "shop/camera": "shopping.electronics",
    "shop/books": "shopping.books",
    "shop/optician": "health.optical", "shop/hearing_aids": "health", "amenity/pharmacy": "health.pharmacy", "amenity/dentist": "health.dental",
    "shop/pet": "pets.food", "amenity/veterinary": "pets.vet",
    "shop/baby_goods": "family",
    "shop/sports": "leisure.sports", "shop/outdoor": "shopping.clothing", "shop/bicycle": "leisure.sports", "leisure/fitness_centre": "leisure.sports", "leisure/sports_centre": "leisure.sports",
    "amenity/cinema": "leisure.events", "tourism/theme_park": "leisure.events", "leisure/indoor_play": "leisure", "leisure/escape_game": "leisure",
    "amenity/casino": "leisure.gambling", "leisure/adult_gaming_centre": "leisure.gambling", "shop/bookmaker": "leisure.gambling",
    "amenity/fuel": "vehicle.fuel", "amenity/car_wash": "vehicle.carwash", "shop/car_repair": "vehicle.maintenance", "shop/tyres": "vehicle.maintenance", "shop/car_parts": "vehicle.maintenance",
    "amenity/vehicle_inspection": "vehicle.maintenance",
    "tourism/hotel": "travel.accommodation", "tourism/motel": "travel.accommodation", "tourism/hostel": "travel.accommodation",
    "shop/travel_agency": "travel.packages", "amenity/car_rental": "travel", "amenity/language_school": "education",
}
# a name of several tags takes the first of these (a filling station with a shop is a filling station)
PRIORITY = ["vehicle.fuel", "vehicle.carwash"]
# the repair brands of cars are the makers ("Ford", "Seat", "Mini"): only the chains of workshops
ONLY = {"shop/car_repair": {"1a autoservice", "A.T.U", "AUTOFIT", "Bosch Car Service", "Carglass", "Euromaster", "First Stop", "junited Autoglas", "mac OIL", "pitstop", "Point S", "Premio", "Wintec Autoglas"}}
# everyday words, first names and surnames that say nothing at all about a booking: never taken
NEVER = """office exchange outfit we stadium picture rainbow pink reserved only change max next closed classic sprint cosmo messer giant specialized stella kult cecil ed me
sonder vib ara coco lap habitat teo elli hammer centershop jawoll springfield sky hit np lotto alex coach christ adler granit hay picard aigner globus westfalen
tribe locke greet nobu romantik renaissance courtyard pullman hampton catalonia garner mikel aida persona roots puma spar casino champion guess change rainbow
frei freie markant metro zero mango pimkie best wash boss könig logo mobile kind yours stadler kamp alliance national api ip erg schmidt fuchs happ schaper wünsche grimminger
nahrstedt pustet allwörden coles jacks kisters heberer barbarossa cappuccino keim bode kaisers royal""".split()
# names of two or more words that a person or anybody could be: they count only as the whole counterparty
PERSONS = {"peter hahn", "tom tailor", "gina laura", "emil reimann", "karl lagerfeld", "thomas sabo", "jil sander", "paul smith", "kate spade", "michael kors", "marc cain",
           "marc o polo", "betty barclay", "gerry weber", "ulla popken", "jack wolfskin", "peter pane", "city kiosk", "city outlet", "stop cafe", "coffee lab", "coffee time",
           "new style", "super cut", "top hair", "the sting", "just over the top", "fritz berger", "thomas philipps sonderposten", "witt weiden", "hans im gluck", "moser trachtenwelt",
           "jeans fritz", "giorgio armani", "max mara", "giovanni l", "schuh mann", "david lloyd", "cafe del sol", "big chefs", "eat happy", "new look"}
# generic words an OpenStreetMap match name can be
GENERIC = """backerei baeckerei bakery cafe restaurant apotheke pharmacy friseur hotel hostel bank shop store markt supermarkt kiosk tankstelle getraenke getraenkemarkt
optiker drogerie kaufhaus discount baumarkt moebel autohaus werkstatt bistro imbiss""".split()


def fold(text):
    text = text.upper().replace("Ä", "AE").replace("Ö", "OE").replace("Ü", "UE").replace("ẞ", "SS").replace("ß", "SS")
    text = "".join(c for c in unicodedata.normalize("NFKD", text) if not unicodedata.combining(c))
    return " ".join("".join(c if c.isalnum() else " " for c in text).split())


def latin(text):
    return all(not c.isalpha() or unicodedata.name(c, "").startswith("LATIN") for c in text)


def germany(item):
    where = item.get("locationSet", {})
    return any(x in where.get("include", []) for x in ("de", "001", "150", "155", "eu")) and "de" not in where.get("exclude", [])


def main(path):
    with open(path, encoding="utf-8") as f:
        index = json.load(f)
    chains = {}  # folded name -> (key, {folded spelling: spelling})
    for tag_path, part in sorted(index["nsi"].items()):
        if not tag_path.startswith("brands/"):
            continue
        tag = "/".join(tag_path.split("/")[1:3])
        if tag not in TAGS:
            continue
        for item in part["items"]:
            if not germany(item):
                continue
            name = re.sub(r"\s*\(.*\)$", "", item["displayName"]).strip()
            if tag in ONLY and name not in ONLY[tag]:
                continue
            tags = item.get("tags", {})
            spellings = [name, tags.get("name", ""), tags.get("brand", ""), tags.get("short_name", "")] + item.get("matchNames", [])
            found = {}
            for spelling in spellings:
                key = fold(spelling)
                if latin(spelling) and key and len(key) > 1 and key.lower() not in NEVER and key.lower() not in GENERIC and not key.isdigit():
                    found.setdefault(key, re.sub(r"[\t|]", " ", spelling).strip())
            if not found or fold(name).lower() in NEVER:
                continue
            entry = chains.setdefault(fold(name), [set(), {}])
            entry[0].add(TAGS[tag])
            entry[1].update(found)
    # a spelling two categories claim says nothing; a priority category wins
    claims = {}
    for keys, spellings in chains.values():
        for s in spellings:
            claims.setdefault(s, set()).update(keys)

    def one(keys):
        for p in PRIORITY:
            if p in keys:
                return p
        return next(iter(keys)) if len(keys) == 1 else None

    lines = []
    for folded, (keys, spellings) in sorted(chains.items()):
        key = one(keys)
        if key is None:
            continue
        kept = sorted((s, raw) for s, raw in spellings.items() if one(claims[s]) == key)
        weak = [(s, r) for s, r in kept if len(s.split()) == 1 or s.lower() in PERSONS]
        strong = [(s, r) for s, r in kept if (s, r) not in weak]
        for group, flag in ((strong, ""), (weak, "w")):
            if group:
                lines.append("|".join(r for _, r in group) + "\t" + key + ("\t" + flag if flag else ""))
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    with open(OUT, "w", encoding="utf-8", newline="\n") as f:
        f.write("# Made by scripts/chains.py from the Name Suggestion Index " + index["_meta"]["version"] + " (BSD-3-Clause, chains.LICENSE.txt). Do not edit by hand.\n")
        f.write("\n".join(lines) + "\n")
    print(len(chains), "chains,", len(lines), "lines,", os.path.getsize(OUT), "bytes")


if __name__ == "__main__":
    main(sys.argv[1])
