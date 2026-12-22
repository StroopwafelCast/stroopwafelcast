#!/bin/sh
# The wizard's page, for an installation and an upgrade (pack.sh copies it to upgrade_uifile.sh): the shared folder that
# StroopwafelCast may read (conf/resource). DSM needs a name each time, also in an upgrade: without one, "data-share"
# fails and the package does not start. So the answer of the installation comes back here (scripts/postinst).
share="$(head -n 1 /var/packages/stroopwafelcast/var/share 2> /dev/null | tr -d '"\\')"
cat > "$SYNOPKG_TEMP_LOGFILE" <<EOF
[
  {
    "step_title": "Your media",
    "invalid_next_disabled_v2": true,
    "items": [
      {
        "type": "combobox",
        "desc": "StroopwafelCast gets read-only access to this shared folder. DSM makes the folder if it does not exist.",
        "subitems": [
          {
            "key": "wizard_share",
            "desc": "Shared folder",
            "defaultValue": "${share:-video}",
            "editable": true,
            "mode": "remote",
            "valueField": "name",
            "displayField": "name",
            "api_store": {
              "api": "SYNO.Core.Share",
              "method": "list",
              "version": 1,
              "baseParams": { "shareType": "all", "limit": -1, "offset": 0 },
              "root": "shares",
              "idProperty": "name",
              "fields": ["name"]
            },
            "validator": { "allowBlank": false }
          }
        ]
      },
      {
        "desc": "Do not choose <b>homes</b>: it has the private files of every user."
      },
      {
        "desc": "You can give access to more folders later: Control Panel → Shared Folder → Edit → Permissions → <b>System internal user</b> → <b>stroopwafelcast</b>."
      }
    ]
  }
]
EOF
exit 0
