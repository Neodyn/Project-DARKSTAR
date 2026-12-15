"""Writes one empty DCS mission per map, for `Darkstar.exe --taxi-check`.

The taxi check needs a running mission on the map it checks: the airfields, runways and parking
spots come from DCS itself, through DCS-gRPC's Eval, and DCS only answers while a mission runs.
These missions hold nothing but the map - no units, no slots, no triggers, no script. DCS-gRPC is
expected to start on its own (`autostart = true` in dcs-grpc.lua, as the manual sets it up).

Standard library only, and deterministic: the same script writes byte-identical files, so a
re-run shows no change unless something here changed.

    python tools/taxi-check-missions/make_missions.py

writes dcs/Missions/TaxiCheck/Darkstar-TaxiCheck-<map>.miz.
"""
import os
import zipfile

# The theatre names DCS uses (the self_ID in each terrain's entry.lua). A mission for a map that
# is not installed is simply refused by DCS when loaded; nothing else is affected.
MAPS = [
    ("Caucasus", "Caucasus"),
    ("Nevada", "Nevada"),
    ("Normandy", "Normandy"),
    ("PersianGulf", "Persian Gulf"),
    ("TheChannel", "The Channel"),
    ("Syria", "Syria"),
    ("MarianaIslands", "Mariana Islands"),
    ("Falklands", "South Atlantic"),
    ("SinaiMap", "Sinai"),
    ("Kola", "Kola"),
    ("Afghanistan", "Afghanistan"),
    ("Iraq", "Iraq"),
]

OUT = os.path.join(os.path.dirname(__file__), "..", "..", "dcs", "Missions", "TaxiCheck")
STAMP = (2026, 1, 1, 0, 0, 0)


def lua(value, indent=0):
    """A Python value as a Lua table constructor, in the layout the mission editor writes."""
    pad = "    " * indent
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, (int, float)):
        return repr(value)
    if isinstance(value, str):
        return '"' + value.replace("\\", "\\\\").replace('"', '\\"').replace("\n", "\\n") + '"'
    if isinstance(value, list):
        value = {i + 1: v for i, v in enumerate(value)}
    if isinstance(value, dict):
        if not value:
            return "{}"
        lines = ["{"]
        for key, item in value.items():
            k = f"[{key}]" if isinstance(key, int) else f'["{key}"]'
            lines.append(f"{pad}    {k} = {lua(item, indent + 1)},")
        lines.append(pad + "}")
        return "\n".join(lines)
    raise TypeError(type(value))


def side(name):
    return {"bullseye": {"x": 0, "y": 0}, "nav_points": {}, "name": name, "country": {}}


def empty_rules():
    return {"conditions": {}, "actions": {}, "func": {}}


def mission(theatre):
    calm = {"speed": 0, "dir": 0}
    return {
        "requiredModules": {},
        "date": {"Day": 21, "Year": 2016, "Month": 6},
        "trig": {"actions": {}, "events": {}, "custom": {}, "func": {}, "flag": {},
                 "conditions": {}, "customStartup": {}, "funcStartup": {}},
        "result": {"offline": empty_rules(), "total": 0, "blue": empty_rules(), "red": empty_rules()},
        "maxDictId": 5,
        "pictureFileNameN": {},
        "groundControl": {"isPilotControlVehicles": False, "roles": {
            role: {"neutrals": 0, "blue": 0, "red": 0}
            for role in ("artillery_commander", "instructor", "observer", "forward_observer")}},
        "goals": {},
        "weather": {
            "atmosphere_type": 0,
            "wind": {"at8000": calm, "at2000": calm, "atGround": calm},
            "enable_fog": False,
            "groundTurbulence": 0,
            "enable_dust": False,
            "season": {"temperature": 20},
            "type_weather": 0,
            "modifiedTime": False,
            "cyclones": {},
            "name": "Summer, clean sky",
            "fog": {"thickness": 0, "visibility": 0},
            "visibility": {"distance": 80000},
            "clouds": {"thickness": 200, "density": 0, "base": 3000, "iprecptns": 0},
            "dust_density": 0,
            "qnh": 760,
        },
        "theatre": theatre,
        "triggers": {"zones": {}},
        "map": {"centerY": 0, "zoom": 1000000, "centerX": 0},
        "coalitions": {"neutrals": {}, "blue": [2], "red": [0]},
        "descriptionText": "DictKey_descriptionText_1",
        "pictureFileNameR": {},
        "descriptionNeutralsTask": "DictKey_descriptionNeutralsTask_4",
        "descriptionBlueTask": "DictKey_descriptionBlueTask_3",
        "descriptionRedTask": "DictKey_descriptionRedTask_2",
        "pictureFileNameB": {},
        "coalition": {"neutrals": side("neutrals"), "blue": side("blue"), "red": side("red")},
        "sortie": "DictKey_sortie_5",
        "version": 21,
        "trigrules": {},
        "currentKey": 0,
        "start_time": 43200,
        "forcedOptions": {},
        "failures": {},
    }


def files(theatre, title):
    description = (f"Empty mission on {title} for the Darkstar taxi check. No units, no slots, no scripts.\n"
                   "Start it, then run Darkstar.exe --taxi-check on the server. "
                   "The report is written to taxi-check\\taxi-check-" + theatre + ".html next to Darkstar.exe.")
    return {
        "mission": "mission = \n" + lua(mission(theatre)) + " -- end of mission\n",
        "options": "options = \n" + lua({"difficulty": {}, "miscellaneous": {}, "plugins": {}}) + " -- end of options\n",
        "warehouses": "warehouses = \n" + lua({"airports": {}, "warehouses": {}}) + " -- end of warehouses\n",
        "theatre": theatre,
        "l10n/DEFAULT/dictionary": "dictionary = \n" + lua({
            "DictKey_descriptionText_1": description,
            "DictKey_descriptionRedTask_2": "",
            "DictKey_descriptionBlueTask_3": "",
            "DictKey_descriptionNeutralsTask_4": "",
            "DictKey_sortie_5": f"Darkstar taxi check - {title}",
        }) + " -- end of dictionary\n",
        "l10n/DEFAULT/mapResource": "mapResource = \n{} -- end of mapResource\n",
    }


def main():
    os.makedirs(OUT, exist_ok=True)
    for theatre, title in MAPS:
        path = os.path.join(OUT, f"Darkstar-TaxiCheck-{theatre}.miz")
        with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as miz:
            for name, text in files(theatre, title).items():
                info = zipfile.ZipInfo(name, STAMP)
                info.compress_type = zipfile.ZIP_DEFLATED
                miz.writestr(info, text.encode("utf-8"))
        print(os.path.normpath(path))


if __name__ == "__main__":
    main()
