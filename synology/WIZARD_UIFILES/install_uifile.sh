#!/bin/sh
# The wizard's page, for an installation and an upgrade (pack.sh copies it to upgrade_uifile.sh): the shared folder that
# StroopwafelCast may read (conf/resource). DSM needs a name each time, also in an upgrade: without one, "data-share"
# fails and the package does not start. So the answer of the installation comes back here (scripts/postinst).
# The list is made here and not by DSM: DSM selects its first folder when "video" does not exist.
clean() { tr -d '"\\'; }
saved="$(head -n 1 /var/packages/stroopwafelcast/var/share 2> /dev/null | clean)"
folders="$(for path in /volume[0-9]*/*/; do name="${path%/}"; echo "${name##*/}"; done | grep -Ev '^([@#.*]|lost\+found$)' | clean | sort -u)"
has() { printf '%s\n' "$folders" | grep -Fxq "$1"; }

data=""
add() { data="$data${data:+, }[\"$1\", \"$2\"]"; }
has video || add "video (new)" video
if [ -n "$saved" ] && [ "$saved" != video ] && ! has "$saved"; then add "$saved" "$saved"; fi
while read -r name; do [ -n "$name" ] && add "$name" "$name"; done <<EOF
$folders
EOF

# Only when the user homes are on in DSM.
tip=""
if has homes; then
  tip='{ "desc": "Tip: use a folder with only media. <b>homes</b> also works, but includes everyone’s private files." },'
fi
# Without a list (if DSM hides the folders from this script), a name can be typed.
editable=false
[ -n "$folders" ] || editable=true

cat > "$SYNOPKG_TEMP_LOGFILE" <<EOF
[
  {
    "step_title": "Your media",
    "invalid_next_disabled_v2": true,
    "items": [
      {
        "type": "combobox",
        "desc": "StroopwafelCast gets read-only access to this shared folder:",
        "subitems": [
          {
            "key": "wizard_share",
            "desc": "Shared folder",
            "defaultValue": "${saved:-video}",
            "editable": $editable,
            "mode": "local",
            "valueField": "value",
            "displayField": "display",
            "store": {
              "xtype": "arraystore",
              "fields": ["display", "value"],
              "data": [$data]
            },
            "validator": { "allowBlank": false }
          }
        ]
      },
      $tip
      {
        "desc": "You can add more folders later in Control Panel → Shared Folder."
      }
    ]
  }
]
EOF
exit 0
