"""Writes one empty DCS mission per map, for `Darkstar.exe --taxi-check`.

The taxi check needs a running mission on the map it checks: the airfields, runways and parking
spots come from DCS itself, through DCS-gRPC's Eval, and DCS only answers while a mission runs.
These missions hold the map and nothing else that matters - no units - but what a dedicated server
needs to start one, learnt from a mission that does start there:

  * a slot: a server greys out a mission nobody could join. An observer slot per side needs no
    aircraft and no position, so it works on every map;
  * the mission editor's format (version 23, full country lists, drawings, options);
  * one trigger at mission start loading DCS-gRPC, as DCS-gRPC's own example mission does - in
    pcall, so a server that already starts it itself (autostart) only logs a line.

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

# The mission editor's defaults (DCS 2.9, mission format 23), as it writes them into an empty
# mission: the country lists of the three sides and the game options a mission carries.
COALITIONS = {'blue': [21, 23, 11, 25, 8, 80, 28, 26, 13, 30, 5, 16, 6, 31, 32, 15, 20, 12, 40, 41, 44, 9, 46,
          10, 3, 4, 1, 2],
 'red': [18, 24, 27, 81, 0, 43, 19, 47],
 'neutrals': [70, 83, 65, 86, 64, 63, 76, 84, 29, 62, 78, 87, 61, 33, 60, 17, 34, 35, 69, 36, 59,
              37, 71, 79, 58, 57, 56, 55, 88, 38, 73, 39, 89, 54, 77, 72, 42, 85, 75, 45, 53, 22,
              52, 66, 51, 74, 82, 7, 68, 50, 49, 48, 67, 90, 91, 92]}

DIFFICULTY = {'RBDAI': True,
 'autoTrimmer': False,
 'avionicsLanguage': 'native',
 'birds': 0,
 'cockpitStatusBarAllowed': False,
 'cockpitVisualRM': False,
 'controlsIndicator': True,
 'easyCommunication': True,
 'easyFlight': False,
 'externalViews': True,
 'fuel': False,
 'gWarmUp': False,
 'geffect': 'realistic',
 'hideStick': False,
 'iconsTheme': 'nato',
 'immortal': False,
 'labels': 1,
 'map': True,
 'miniHUD': False,
 'optionsView': 'optview_all',
 'padlock': True,
 'permitCrash': True,
 'radio': False,
 'reports': True,
 'setGlobal': True,
 'spectatorExternalViews': True,
 'spottingDot': 3,
 'tips': True,
 'units': 'imperial',
 'unrestrictedSATNAV': False,
 'userMarks': True,
 'userSnapView': True,
 'wakeTurbulence': False,
 'weapons': False}

MISCELLANEOUS = {'Coordinate_Display': 'Lat Long',
 'F2_view_effects': 1,
 'TrackIR_external_views': True,
 'accidental_failures': False,
 'allow_server_screenshots': True,
 'autologin': True,
 'backup': False,
 'backupTime': 5,
 'chat_window_at_start': True,
 'collect_stat': False,
 'collect_stat_defined': True,
 'f10_awacs': True,
 'f11_free_camera': True,
 'f5_nearest_ac': True,
 'force_feedback_enabled': True,
 'force_feedback_enabled_custom_pedals': False,
 'force_feedback_enabled_custom_stick': False,
 'geo_grid_visible': False,
 'headmove': False,
 'launcher': True,
 'mgrs_grid_visible': True,
 'push_starthere': True,
 'show_pilot_body': False,
 'synchronize_controls': False}

# What the mission runs at start: DCS-gRPC's own call, guarded. No double quotes - it is put
# into a_do_script("...") as it is.
GRPC_LOAD = ("if GRPC and GRPC.load then local ok, err = pcall(GRPC.load) "
             "if not ok then env.info('Darkstar taxi check: GRPC.load: ' .. tostring(err)) end end")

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
    roles = ("instructor", "observer", "artillery_commander", "forward_observer")
    drawing_roles = ("ArtilleryCommander", "Pilot", "Instructor", "Observer", "ForwardObserver", "Spectrator")
    return {
        "requiredModules": {},
        "date": {"Day": 21, "Year": 2016, "Month": 6},
        "trig": {"actions": [f'a_do_script("{GRPC_LOAD}");'], "events": {}, "custom": {}, "func": {},
                 "flag": [True], "conditions": ["return(true)"], "customStartup": {},
                 "funcStartup": ["if mission.trig.conditions[1]() then mission.trig.actions[1]() end"]},
        "result": {"offline": empty_rules(), "total": 0, "blue": empty_rules(), "red": empty_rules()},
        "maxDictId": 5,
        "pictureFileNameN": {},
        # One observer slot per side: something to join, so the server lists the mission as startable.
        "groundControl": {"isPilotControlVehicles": False,
                          "roles": {role: {"neutrals": 0, "blue": 1 if role == "observer" else 0,
                                           "red": 1 if role == "observer" else 0} for role in roles},
                          "passwords": {role: {} for role in roles}},
        "drawings": {"options": {"hiddenOnF10Map": {r: {"Neutral": False, "Red": False, "Blue": False} for r in drawing_roles}},
                     "layers": [{"visible": True, "name": n, "objects": {}} for n in ("Red", "Blue", "Neutral", "Common", "Author")]},
        "pictureFileNameServer": {},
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
            "clouds": {"thickness": 200, "density": 0, "base": 3000, "iprecptns": 0, "preset": "Preset2"},
            "dust_density": 0,
            "qnh": 760,
            "halo": {"preset": "off"},
        },
        "theatre": theatre,
        "triggers": {"zones": {}},
        "map": {"centerY": 0, "zoom": 1000000, "centerX": 0},
        "coalitions": COALITIONS,
        "descriptionText": "DictKey_descriptionText_1",
        "pictureFileNameR": {},
        "descriptionNeutralsTask": "DictKey_descriptionNeutralsTask_4",
        "descriptionBlueTask": "DictKey_descriptionBlueTask_3",
        "descriptionRedTask": "DictKey_descriptionRedTask_2",
        "pictureFileNameB": {},
        "coalition": {"neutrals": side("neutrals"), "blue": side("blue"), "red": side("red")},
        "sortie": "DictKey_sortie_5",
        "version": 23,
        "trigrules": [{"rules": {}, "eventlist": "", "predicate": "triggerStart", "comment": "DCS-gRPC",
                       "actions": [{"text": GRPC_LOAD, "predicate": "a_do_script"}]}],
        "currentKey": 0,
        "start_time": 43200,
        "forcedOptions": {},
        "failures": {},
    }


def files(theatre, title):
    description = (f"Empty mission on {title} for the Darkstar taxi check: no units, one observer slot per side, "
                   "and a trigger loading DCS-gRPC at the start.\n"
                   "Start it, then run Darkstar.exe --taxi-check on the server. "
                   "The report is written to taxi-check\\taxi-check-" + theatre + ".html next to Darkstar.exe.")
    return {
        "mission": "mission = \n" + lua(mission(theatre)) + " -- end of mission\n",
        "options": "options = \n" + lua({"playerName": "New callsign", "miscellaneous": MISCELLANEOUS,
                                          "difficulty": DIFFICULTY, "VR": {}, "graphics": {}, "plugins": {},
                                          "format": 1, "sound": {}, "views": {}}) + " -- end of options\n",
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
