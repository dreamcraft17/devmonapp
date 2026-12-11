#!/bin/sh
# Hapus Device Monitor dari macOS.  Jalankan: sudo /usr/local/devicemonitor/uninstall.sh
set -e
if [ "$(id -u)" != "0" ]; then echo "Jalankan dengan sudo." >&2; exit 1; fi
# Perlu kata sandi dari Departemen IT (IT bisa mengisi lewat env DM_UNINSTALL_PASSWORD untuk otomasi).
AGENT=/usr/local/devicemonitor/DeviceMonitor.Agent
PW="${DM_UNINSTALL_PASSWORD:-}"
tries=0
while :; do
  if [ -z "$PW" ]; then
    printf "Kata sandi dari Departemen IT: " >&2; read -r -s PW </dev/tty || exit 1; echo >&2
  fi
  if printf '%s\n' "$PW" | "$AGENT" verify-password; then break; fi
  tries=$((tries+1)); PW=""
  echo "Kata sandi salah." >&2
  [ "$tries" -ge 3 ] && { echo "Dibatalkan." >&2; exit 1; }
done
unset PW
LABEL=id.devicemonitor.agent
/bin/launchctl bootout system/$LABEL 2>/dev/null || true
rm -f /Library/LaunchDaemons/$LABEL.plist
NLABEL=id.devicemonitor.notifier
CUID=$(/usr/bin/stat -f%u /dev/console 2>/dev/null || echo 0)
[ "$CUID" != "0" ] && /bin/launchctl bootout gui/$CUID/$NLABEL 2>/dev/null || true
rm -f /Library/LaunchAgents/$NLABEL.plist
rm -rf "/Applications/Device Monitor Status.app"
rm -rf "/Applications/Device Monitor Notifier.app"
/usr/sbin/pkgutil --forget id.devicemonitor.pkg >/dev/null 2>&1 || true
echo "Dihapus. Data lokal di '/Library/Application Support/DeviceMonitor' dibiarkan; hapus manual bila perlu."
rm -rf /usr/local/devicemonitor
