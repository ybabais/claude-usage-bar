#!/bin/sh
# Lance Claude Usage avec un Python du système qui a PyGObject (python3-gi).
for p in /usr/bin/python3 /usr/bin/python3.*[0-9]; do
  [ -x "$p" ] && "$p" -c 'import gi' 2>/dev/null && exec "$p" "@APP@" "$@"
done
echo "Claude Usage : python3-gi est introuvable (sudo apt install python3-gi)." >&2
exit 1
