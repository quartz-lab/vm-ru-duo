"""Return only the active Valheim profile name and path, without other Gale preferences."""

import json
import os
from pathlib import Path
import sqlite3
import sys


database = Path(os.environ["APPDATA"]) / "com.kesomannen.gale" / "data.sqlite3"
with sqlite3.connect(database.as_uri() + "?mode=ro", uri=True) as db:
    if len(sys.argv) > 1:
        row = db.execute("SELECT name,path FROM profiles WHERE game_slug='valheim' AND name=?",
                         (sys.argv[1],)).fetchone()
    else:
        row = db.execute("""
            SELECT p.name,p.path FROM managed_games g JOIN profiles p ON p.id=g.active_profile_id
            WHERE g.slug='valheim'
        """).fetchone()
if not row:
    raise SystemExit("Профиль Valheim не найден в Gale.")
print(json.dumps(dict(name=row[0], path=row[1])))
