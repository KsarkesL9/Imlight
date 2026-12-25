# Makes Patches.wad: the reagent, recipes and texts of Patches' crafting (gear: items.csv; jewels, pins, reagents and
# spellements: extras.csv), which the server holds inside Imlight.CoreLib.dll and install.ps1 puts into the game's Root.wad. Run it
# again after changing either list:
#   python make-pack.py "<...>/Wizard101/Data/GameData"
# Every new file is a copy of one of the game's own with a few values changed, so the game reads it as its own.
import csv, os, random, struct, sys, zlib

GAME, HERE = sys.argv[1], os.path.dirname(os.path.abspath(__file__))
REAGENT = 90000001  # far above KingsIsle's own item numbers (1.8 million in December 2026)
REAGENT_FILE = 'ObjectData/Reagents/Patches-Golden-Patchling.xml'
# At most 16 tabs: the game's own stations have no more.
TABS = {1: 'First Steps', 10: 'Apprentice', 20: 'Explorer', 30: 'Zeus', 40: 'Royal Guard', 50: 'Dragonspyre',
        60: 'Waterworks', 70: 'Poseidon', 90: 'Hades', 100: 'Darkmoor', 130: 'Vanguard', 150: 'Merciless', 160: 'Aeon',
        170: 'Dream Reaver', 180: 'Abomination', 190: 'Sinek'}
JEWEL_TABS = ['Circle Jewels', 'Square Jewels', 'Triangle Jewels', 'Tear Jewels', 'Pet Jewels', 'Sword Pins', 'Shield Pins', 'Power Pins']
REAGENT_TABS = ['Rare Finds', 'Motes', 'Gauntlet Houses', 'Boss Rematches', 'Raids']
SPELLEMENT_TABS = ['Level 1-20', 'Level 30', 'Level 40', 'Level 50', 'Level 60-90', 'Level 100-120', 'Level 130-150', 'Level 160-190']
TEXTS = {
    'Reagents': [
        ('PatchlingName', 'Golden Patchling'),
        ('PatchlingDesc', "A tiny golden monkey stuffed with pure server magic. Bring it to Patches in the Commons, who "
                          "stitches the Spiral's finest gear. Earned only by playing.")],
    'Crafting': [(f'GearSet_Patches_{n}', f'Level {tier}: {name}') for n, (tier, name) in enumerate(TABS.items(), 1)]
                + [(f'GearSet_Patches_J{n}', name) for n, name in enumerate(JEWEL_TABS, 1)]
                + [(f'GearSet_Patches_R{n}', name) for n, name in enumerate(REAGENT_TABS, 1)]
                + [(f'GearSet_Patches_S{n}', name) for n, name in enumerate(SPELLEMENT_TABS, 1)],
}


def string_hash(text):
    """The game's name hash (Imcodec's StringHash): a recipe's template id must be the hash of its name."""
    result, left, right = 0, 0, 32
    for char in text.encode('latin1'):
        value = char - 32
        result ^= value << left
        if left > 24:
            result ^= value >> right
        left, right = (left + 5, right - 5) if left + 5 < 32 else (left - 27, right + 27)
    result &= 0xFFFFFFFF
    return -result & 0xFFFFFFFF if result & 0x80000000 else result


class Wad:
    def __init__(self, path):
        self.file = open(path, 'rb')
        magic, version, count = struct.unpack('<5sII', self.file.read(13))
        if magic != b'KIWAD':
            sys.exit(f'{path} is not a game archive.')
        self.file.read(1 if version >= 2 else 0)
        self.entries = {}
        for _ in range(count):
            offset, size, packed, is_packed, _, length = struct.unpack('<IIIBII', self.file.read(21))
            self.entries[self.file.read(length).rstrip(b'\0').decode('latin1')] = (offset, packed if is_packed else size, is_packed)

    def read(self, name):
        offset, length, is_packed = self.entries[name]
        self.file.seek(offset)
        data = self.file.read(length)
        return zlib.decompress(data) if is_packed else data


def text(value):
    data = value.encode('latin1')
    return (bytes([len(data) * 2]) if len(data) < 128 else struct.pack('<I', len(data) * 2 + 1)) + data


def number(value):
    return struct.pack('<I', value)


def template_id(value):
    return struct.pack('<Q', value)


class Template:
    """
    A game file: 'BINd', flags, the class's hash and size, then each property as size, name hash and value. Sizes are in
    bits. A yes/no value is a single bit, and the property after it starts there: its size counts the 7 bits skipped.
    """

    def __init__(self, data):
        self.head, self.properties = data[:12], []
        at = 16 * 8
        while at + 7 < len(data) * 8:
            start = (at + 7) // 8
            bits, name = struct.unpack_from('<II', data, start)
            at += bits
            self.properties.append([name, at % 8 == 1, data[start + 8:(at + 7) // 8]])

    def __getitem__(self, name):
        return next(p[2] for p in self.properties if p[0] == PROPERTIES[name])

    def __setitem__(self, name, value):
        next(p for p in self.properties if p[0] == PROPERTIES[name])[2] = value

    def data(self):
        body, skipped = b'', 0
        for name, is_bit, value in self.properties:
            body += struct.pack('<II', skipped + (8 + len(value)) * 8 - (7 if is_bit else 0), name) + value
            skipped = 7 if is_bit else 0
        return self.head + struct.pack('<I', (len(body) + 4) * 8 - skipped) + body


# The property name hashes, as the game files have them (Imcodec's type list).
PROPERTIES = {
    'm_recipeName': 0xC5668ED4, 'm_ingredients': 0x3F49ED56, 'm_displayKey': 0xB4338B9A, 'm_itemID': 0x21F292F4,
    'm_adjectives': 0xB0E5DFBD, 'm_school': 0x915990A3, 'm_categoryKey': 0xD92D5CE2, 'm_objectName': 0x8071C6F3,
    'm_templateID': 0x4CB232F6, 'm_adjectiveList': 0xBE731606, 'm_displayName': 0x91D8BC92, 'm_description': 0x624F765F,
}


def ingredient(item, quantity):
    properties = [(64, 0x21F292F4, template_id(item)), (0, 0xCC6A4B4A, text('')), (0, 0x0A160539, number(quantity)),
                  (0, 0x681B0337, text('')), (0, 0xC781BA0D, text('INGREDIENT_REAGENT'))]
    body = b''.join(struct.pack('<II', (8 + len(value)) * 8, name) + value for _, name, value in properties)
    return struct.pack('<II', 0x09FBC449, (len(body) + 4) * 8) + body


def template_files(data):
    """The game's list of template numbers and their files (a zlib-packed object: one list of name and number)."""
    data = zlib.decompress(data[13:])
    count, at, files = struct.unpack_from('<I', data, 16)[0] >> 1, 20, {}
    for _ in range(count):
        end = at + 4 + struct.unpack_from('<I', data, at + 4)[0] // 8
        name_end = at + 8 + struct.unpack_from('<I', data, at + 8)[0] // 8
        name = data[at + 16:name_end]
        files[struct.unpack_from('<I', data, end - 4)[0]] = (name[4:] if name[0] & 1 else name[1:]).decode('latin1')
        at = end
    assert at == len(data)
    return files


root, recipes = Wad(f'{GAME}/Root.wad'), Wad(f'{GAME}/Recipes-WorldData.wad')
files = template_files(root.read('TemplateManifest.xml'))
model_reagent = root.read('ObjectData/Reagents/Drop-SIT-Gauntlet-03.xml')
model_recipe = recipes.read('ObjectData/PVP_Recipes/Recipe-Hat-WM5-Hat-Crafted-Tier6.xml')
assert Template(model_reagent).data() == model_reagent and Template(model_recipe).data() == model_recipe

pack, ids = {}, {REAGENT: REAGENT_FILE}
reagent = Template(model_reagent)
reagent['m_objectName'] = text('Golden Patchling')
reagent['m_templateID'] = number(REAGENT)
reagent['m_displayName'] = text('Reagents_PatchlingName')
reagent['m_description'] = text('Reagents_PatchlingDesc')
# No ReagentDrop and the like: the house reagent sellers sell every reagent that has one of those.
flags = ['Patches-Golden-Patchling.AdjRef', 'Reagent', 'Crafted', 'FLAG_NoAuction', 'FLAG_NoTrade', 'DontDoubleReagent']
reagent['m_adjectiveList'] = bytes([len(flags) * 2]) + b''.join(map(text, flags))
pack[REAGENT_FILE] = reagent.data()

tabs = {tier: n for n, tier in enumerate(TABS, 1)}
with open(os.path.join(HERE, 'items.csv'), encoding='utf8') as rows:
    schools = {}
    for row in csv.DictReader(rows):
        row.update(start=f"{row['school']}-{int(row['tier']):03}-{row['slot']}-", tab=str(tabs[int(row['tier'])]), order=int(row['tier']), count='1')
        schools.setdefault(row['school'], []).append(row)
with open(os.path.join(HERE, 'extras.csv'), encoding='utf8') as rows:
    for row in csv.DictReader(rows):
        # PatchesGear.MakesOf reads how many a craft makes from the x in the name.
        row.update(start=f"{row['shop']}-{row['school']}-x{row['count']}-", order=(int(row['tab']), int(row['level'])), tab=row['shop'][0] + row['tab'])
        schools.setdefault(row['shop'] + row['school'], []).append(row)
for rows in schools.values():
    for place, row in enumerate(sorted(rows, key=lambda row: row['order'])):
        # The game shows a school's recipes and tabs in the order of the recipes' numbers, and a number is the hash of the
        # name: letters and digits are tried at the name's end (the same ones each run) until its number is in the recipe's place.
        start, tries = f"Recipe-Patches-{row['start']}", random.Random(place)
        name = start
        while name == start or string_hash(name) * len(rows) >> 31 != place:
            name = start + ''.join(tries.choices('ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789', k=tries.randint(7, 12)))
        item, path = int(row['item']), f'ObjectData/Patches_Recipes/{name}.xml'
        recipe = Template(model_recipe)
        recipe['m_recipeName'] = text(name)
        recipe['m_ingredients'] = bytes([2]) + ingredient(REAGENT, int(row['price']))
        recipe['m_displayKey'] = Template(root.read(files[item]))['m_displayName']
        if row['count'] != '1':
            words = (f'PatchlingName{item}', f"{row['name']} ({row['count']})")
            if words not in TEXTS['Reagents']:  # the Sun spells' spellements are on every school's list
                TEXTS['Reagents'].append(words)
            recipe['m_displayKey'] = text(f'Reagents_PatchlingName{item}')
        recipe['m_itemID'] = template_id(item)
        recipe['m_adjectives'] = bytes([2]) + text(name + '.AdjRef')
        recipe['m_school'] = text('' if row['school'] == 'All' else row['school'])
        recipe['m_categoryKey'] = text(f"GearSet_Patches_{row['tab']}")
        number_of = string_hash(name)
        if number_of in files or number_of in ids:
            sys.exit(f'{name}: its number {number_of} is taken; the recipe needs another name.')
        ids[number_of], pack[path] = path, recipe.data()

if REAGENT in files:
    sys.exit('This Root.wad already has Patches in it: use one without (install.ps1 -Remove).')
pack['ids.txt'] = ''.join(f'{i}\t{path}\n' for i, path in sorted(ids.items())).encode()
pack['texts.txt'] = ''.join(f'{table}\t{key}\t{line}\n' for table, lines in TEXTS.items() for key, line in lines).encode()


def checksum(data):
    """The archives' checksum, of the bytes as stored: CRC-32 that starts at 0 and is not inverted."""
    return zlib.crc32(data, 0xFFFFFFFF) ^ 0xFFFFFFFF


names = sorted(pack)
offset = 13 + sum(21 + len(name) + 1 for name in names)
table, body = struct.pack('<5sII', b'KIWAD', 1, len(names)), b''
for name in names:
    packed = zlib.compress(pack[name], 9)
    table += struct.pack('<IIIBII', offset + len(body), len(pack[name]), len(packed), 1, checksum(packed), len(name) + 1) + name.encode() + b'\0'
    body += packed
with open(os.path.join(HERE, 'Patches.wad'), 'wb') as out:
    out.write(table + body)
print(f'{len(ids) - 1} recipes, {len(table + body)} bytes')
